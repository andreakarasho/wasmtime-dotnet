using System.Text;

namespace Wasmtime.Tests;

/// <summary>Borrowed handles, calls within calls and chars, by the API without generated code.</summary>
public unsafe class CallTest
{
    private const uint TypeThing = 1;

    private const string Resources = """
        (component
          (import "host" (instance $host
            (export "thing" (type $thing (sub resource)))
            (export "make" (func (result (own $thing))))
            (export "get" (func (param "self" (borrow $thing)) (result u32)))))
          (alias export $host "thing" (type $thing))
          (core func $make (canon lower (func $host "make")))
          (core func $get (canon lower (func $host "get")))
          (core func $drop (canon resource.drop $thing))
          (core module $M
            (import "h" "make" (func $make (result i32)))
            (import "h" "get" (func $get (param i32) (result i32)))
            (import "h" "drop" (func $drop (param i32)))
            ;; Calls `get` with a borrow of one thing n times, and returns the sum.
            (func (export "run") (param $n i32) (result i32)
              (local $thing i32) (local $sum i32)
              (local.set $thing (call $make))
              (loop $again
                (local.set $sum (i32.add (local.get $sum) (call $get (local.get $thing))))
                (br_if $again (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
              (call $drop (local.get $thing))
              (local.get $sum)))
          (core instance $m (instantiate $M (with "h" (instance
            (export "make" (func $make)) (export "get" (func $get)) (export "drop" (func $drop))))))
          (func (export "run") (param "n" u32) (result u32) (canon lift (core func $m "run"))))
        """;

    // `run` returns what `callback` does.
    private const string Callback = """
        (component
          (import "callback" (func $callback (result u32)))
          (core func $callback' (canon lower (func $callback)))
          (core module $M
            (import "h" "callback" (func $callback (result i32)))
            (func (export "run") (result i32) (call $callback)))
          (core instance $m (instantiate $M (with "h" (instance (export "callback" (func $callback'))))))
          (func (export "run") (result u32) (canon lift (core func $m "run"))))
        """;

    private const string EchoChar = """
        (component
          (core module $M (func (export "echo") (param i32) (result i32) (local.get 0)))
          (core instance $m (instantiate $M))
          (func (export "echo") (param "c" char) (result char) (canon lift (core func $m "echo"))))
        """;

    private sealed class Guest : IDisposable
    {
        private readonly Engine _engine = new();
        private readonly Linker _linker;
        private readonly Component _component;
        public readonly Store Store;
        public readonly ComponentInstance Instance;

        public Guest(string wat, Action<Linker>? define = null)
        {
            _linker = new Linker(_engine);
            define?.Invoke(_linker);
            _component = Component.Compile(_engine, Encoding.UTF8.GetBytes(wat));
            Store = new Store(_engine);
            Instance = Store.GetComponentInstance(_component, _linker);
        }

        public uint Call(string name, params ComponentValue[] args)
        {
            using var results = Instance.Call(name, 1, args);
            return results[0].ToUInt32();
        }

        public void Dispose()
        {
            Store.Dispose();
            _component.Dispose();
            _linker.Dispose();
            _engine.Dispose();
        }
    }

    private static Guest WithThings(ComponentFunctionDelegate get, Action<uint>? dropped = null)
        => new(Resources, linker =>
        {
            using var host = linker.DefineInstance("host");
            host.DefineResource("thing", TypeThing, dropped);
            host.DefineFunction("make", static (_, _, results, cx) => results[0] = ComponentValue.CreateOwnResource(cx, 7, TypeThing));
            host.DefineFunction("get", get);
        });

    private static Guest WithCallback(Func<uint> callback)
        => new(Callback, linker => linker.DefineFunction("callback",
            (_, _, results, _) => results[0] = ComponentValue.CreateUInt32(callback())));

    // ── borrowed handles ──────────────────────────────────────────────────────

    [Fact]
    public void ABorrowThatTheHostDoesNotReadIsGivenBack()
    {
        var dropped = new List<uint>();
        using var guest = WithThings(static (_, _, results, _) => results[0] = ComponentValue.CreateUInt32(1), dropped.Add);

        for (var i = 1; i <= 50; i++)
        {
            Assert.Equal(10u, guest.Call("run", ComponentValue.CreateUInt32(10)));
            Assert.Equal(i, dropped.Count);
        }
    }

    [Fact]
    public void WhatTheHostKeepsIsNotTouchedByTheBorrowsOfACall()
    {
        const int count = 200;
        var kept = new List<ComponentValue>();
        var dropped = 0;
        using var guest = WithThings((_, args, results, cx) =>
        {
            results[0] = ComponentValue.CreateUInt32(args[0].ToResourceRep(cx));
            kept.Add(ComponentValue.CreateOwnResource(cx, (uint)(1000 + kept.Count), TypeThing));
        }, _ => dropped++);

        Assert.Equal(7u * count, guest.Call("run", ComponentValue.CreateUInt32(count)));

        Assert.Equal(1, dropped);
        Assert.Equal(count, kept.Count);
        for (var i = 0; i < count; i++)
        {
            Assert.Equal((uint)(1000 + i), kept[i].ToResourceRep(guest.Store));
            kept[i].Dispose();
        }
    }

    [Fact]
    public void ABorrowThatTheHostReadsAndDropsIsDroppedOnce()
    {
        using var guest = WithThings(static (_, args, results, cx) => results[0] = ComponentValue.CreateUInt32(args[0].ToResourceRepAndDrop(cx)));

        Assert.Equal(21u, guest.Call("run", ComponentValue.CreateUInt32(3)));
    }

    // ── calls within calls ────────────────────────────────────────────────────

    [Fact]
    public void AHostFunctionMayCallAnotherGuest()
    {
        using var inner = WithCallback(static () => 5);
        using var outer = WithCallback(() => inner.Call("run") + 1);

        for (var i = 0; i < 3; i++)
            Assert.Equal(6u, outer.Call("run"));
        Assert.Equal(5u, inner.Call("run"));
    }

    [Fact]
    public void AFailedCallWithinACallLeavesTheOuterOneAlone()
    {
        using var outer = WithCallback(() =>
        {
            // A new one each time: an instance that failed cannot be called again.
            using var inner = WithCallback(static () => throw new InvalidOperationException("not now"));
            Assert.Contains("not now", Assert.Throws<WasmtimeException>(() => inner.Call("run")).Message);
            return 9;
        });

        for (var i = 0; i < 3; i++)
            Assert.Equal(9u, outer.Call("run"));
    }

    [Fact]
    public void BorrowsOfACallWithinACallAreItsOwn()
    {
        using var inner = WithThings(static (_, args, results, cx) => results[0] = ComponentValue.CreateUInt32(args[0].ToResourceRep(cx)));
        using var outer = WithThings((_, args, results, cx) =>
        {
            var sum = inner.Call("run", ComponentValue.CreateUInt32(2));
            results[0] = ComponentValue.CreateUInt32(sum + args[0].ToResourceRep(cx));
        });

        Assert.Equal(3u * 21, outer.Call("run", ComponentValue.CreateUInt32(3)));
    }

    // ── char ──────────────────────────────────────────────────────────────────

    [Fact]
    public void HalfACharIsRefused()
    {
        // Wasmtime would end the process.
        Assert.Throws<ArgumentException>(() => ComponentValue.CreateChar('\uD83D'));
        Assert.Throws<ArgumentException>(() => new ComponentValue('\uDE00'));
    }

    [Fact]
    public void ACharThatNeedsTwoIsNotCutInHalf()
    {
        using var guest = new Guest(EchoChar);
        using var results = guest.Instance.Call("echo", 1, [ComponentValue.CreateChar(new Rune(0x1F600))]);

        Assert.Equal(new Rune(0x1F600), results[0].ToRune());
        InvalidOperationException? error = null;
        try { results[0].ToChar(); }
        catch (InvalidOperationException e) { error = e; }
        Assert.NotNull(error);
    }

    [Fact]
    public void ACharOfOneUnitIsAChar()
    {
        using var guest = new Guest(EchoChar);
        using var results = guest.Instance.Call("echo", 1, [ComponentValue.CreateChar('\u20AC')]);

        Assert.Equal('\u20AC', results[0].ToChar());
    }
}
