using System.Text;

namespace Wasmtime.Tests;

/// <summary>What a guest may do with the folders that <see cref="Store.AddWasiP2"/> gives it.</summary>
public class WasiTest
{
    // `flags` returns the descriptor-flags of the only folder, or -1.
    private const string Wat = """
        (component
          (import "wasi:filesystem/types@0.2.0" (instance $types
            (export "descriptor" (type $descriptor (sub resource)))
            (type $flags' (flags "read" "write" "file-integrity-sync" "data-integrity-sync" "requested-write-sync" "mutate-directory"))
            (export "descriptor-flags" (type $flags (eq $flags')))
            (type $error' (enum "access" "would-block" "already" "bad-descriptor" "busy" "deadlock" "quota" "exist"
              "file-too-large" "illegal-byte-sequence" "in-progress" "interrupted" "invalid" "io" "is-directory" "loop"
              "too-many-links" "message-size" "name-too-long" "no-device" "no-entry" "no-lock" "insufficient-memory"
              "insufficient-space" "not-directory" "not-empty" "not-recoverable" "unsupported" "no-tty" "no-such-device"
              "overflow" "not-permitted" "pipe" "read-only" "invalid-seek" "text-file-busy" "cross-device"))
            (export "error-code" (type $error (eq $error')))
            (export "[method]descriptor.get-flags" (func (param "self" (borrow $descriptor)) (result (result $flags (error $error)))))))
          (alias export $types "descriptor" (type $descriptor))
          (import "wasi:filesystem/preopens@0.2.0" (instance $preopens
            (alias outer 1 $descriptor (type $descriptor'))
            (export "descriptor" (type $descriptor (eq $descriptor')))
            (export "get-directories" (func (result (list (tuple (own $descriptor) string)))))))
          (core module $Memory
            (memory (export "memory") 1)
            (global $next (mut i32) (i32.const 1024))
            (func (export "realloc") (param i32 i32 i32 i32) (result i32)
              (global.get $next)
              (global.set $next (i32.and (i32.add (i32.add (global.get $next) (local.get 3)) (i32.const 7)) (i32.const -8)))))
          (core instance $memory (instantiate $Memory))
          (core func $get-directories (canon lower (func $preopens "get-directories")
            (memory $memory "memory") (realloc (func $memory "realloc"))))
          (core func $get-flags (canon lower (func $types "[method]descriptor.get-flags") (memory $memory "memory")))
          (core module $M
            (import "h" "memory" (memory 1))
            (import "h" "get-directories" (func $get-directories (param i32)))
            (import "h" "get-flags" (func $get-flags (param i32 i32)))
            (func (export "flags") (result i32)
              (call $get-directories (i32.const 0))
              (if (i32.ne (i32.load (i32.const 4)) (i32.const 1)) (then (return (i32.const -1))))
              (call $get-flags (i32.load (i32.load (i32.const 0))) (i32.const 8))
              (if (i32.load8_u (i32.const 8)) (then (return (i32.const -1))))
              (i32.load8_u (i32.const 9))))
          (core instance $m (instantiate $M (with "h" (instance
            (export "memory" (memory $memory "memory"))
            (export "get-directories" (func $get-directories))
            (export "get-flags" (func $get-flags))))))
          (func (export "flags") (result u32) (canon lift (core func $m "flags"))))
        """;

    private const uint Read = 1, MutateDirectory = 32;

    [Theory]
    [InlineData(false, Read)]
    [InlineData(true, Read | MutateDirectory)]
    public void AFolderIsWritableOnlyWhenItWasGivenSo(bool writable, uint expected)
    {
        var folder = (AppContext.BaseDirectory, "/");
        using var engine = new Engine();
        using var linker = new Linker(engine);
        linker.AddWasiP2();
        using var component = Component.Compile(engine, Encoding.UTF8.GetBytes(Wat));
        using var store = new Store(engine);
        store.AddWasiP2(preopenDirs: writable ? null : [folder], writableDirs: writable ? [folder] : null);

        using var results = store.GetComponentInstance(component, linker).Call("flags", 1, []);

        Assert.Equal(expected, results[0].ToUInt32());
    }
}
