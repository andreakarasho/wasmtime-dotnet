using System.Text;

namespace Wasmtime.Tests;

/// <summary>
/// A guest that fails ends its own call only. Run these as an .exe and by dotnet.exe: on
/// Windows only the first has shadow stacks, and guests are compiled in another way for them.
/// </summary>
public class TrapTest
{
    [Theory]
    [InlineData("unreachable", "unreachable")]
    [InlineData("(drop (i32.div_u (i32.const 1) (i32.const 0)))", "integer divide by zero")]
    [InlineData("(drop (i32.div_s (i32.const 0x80000000) (i32.const -1)))", "integer overflow")]
    [InlineData("(drop (i32.trunc_f32_s (f32.const nan)))", "invalid conversion to integer")]
    [InlineData("(drop (i32.load (i32.const 65536)))", "out of bounds memory access")]
    [InlineData("(i32.store (i32.const -1) (i32.const 1))", "out of bounds memory access")]
    [InlineData("(call_indirect (i32.const 0))", "uninitialized element")]
    [InlineData("(call $run)", "call stack exhausted")]
    public void AGuestThatFailsEndsItsOwnCallOnly(string body, string message)
    {
        var wat = $"""
            (component
              (core module $M
                (memory 1)
                (table 1 funcref)
                (func $run (export "run") {body}))
              (core instance $m (instantiate $M))
              (func (export "run") (canon lift (core func $m "run"))))
            """;
        using var engine = new Engine();
        using var linker = new Linker(engine);
        using var component = Component.Compile(engine, Encoding.UTF8.GetBytes(wat));

        for (var i = 0; i < 3; i++)
        {
            using var store = new Store(engine);
            var instance = store.GetComponentInstance(component, linker);
            var error = Assert.ThrowsAny<Exception>(() => instance.Call("run", 0, []).Dispose());
            Assert.Contains(message, error.ToString());
        }
    }
}
