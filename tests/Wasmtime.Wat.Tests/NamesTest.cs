using System.Text;
using static Wit.Tests.Names;

namespace Wasmtime.Tests;

/// <summary>
/// Names of enums, flags, variants and records in values that the generated code hands to
/// Wasmtime, which frees what it is given: the names the generated code keeps must outlive it.
/// </summary>
public class NamesTest
{
    // Enough for the memory of a freed name to be used for something else.
    private const int Calls = 200;

    private const string Wat = """
        (component
          (import "tests:names/host@0.1.0" (instance $host
            (type $color' (enum "red" "green"))
            (export "color" (type $color (eq $color')))
            (type $permission' (flags "read" "write"))
            (export "permission" (type $permission (eq $permission')))
            (type $shape' (variant (case "dot") (case "line")))
            (export "shape" (type $shape (eq $shape')))
            (type $point' (record (field "x" u32) (field "y" u32)))
            (export "point" (type $point (eq $point')))
            (export "get-color" (func (result $color)))
            (export "get-permission" (func (result $permission)))
            (export "get-shape" (func (result $shape)))
            (export "echo" (func (param "c" char) (result char)))))
          (alias export $host "color" (type $color))
          (alias export $host "point" (type $point))
          (core func $get-color (canon lower (func $host "get-color")))
          (core func $get-permission (canon lower (func $host "get-permission")))
          (core func $get-shape (canon lower (func $host "get-shape")))
          (core func $echo (canon lower (func $host "echo")))
          (core module $M
            (func (export "maybe-color") (param $some i32) (param $color i32) (result i32)
              (select (local.get $color) (i32.const -1) (local.get $some)))
            (func (export "maybe-point") (param $some i32) (param $x i32) (param $y i32) (result i32)
              (select (i32.add (local.get $x) (local.get $y)) (i32.const -1) (local.get $some))))
          (core instance $m (instantiate $M))
          (func (export "color") (result u32) (canon lift (core func $get-color)))
          (func (export "permission") (result u32) (canon lift (core func $get-permission)))
          (func (export "shape") (result u32) (canon lift (core func $get-shape)))
          (func (export "echo-char") (param "c" char) (result char) (canon lift (core func $echo)))
          (func (export "maybe-color") (param "c" (option $color)) (result u32)
            (canon lift (core func $m "maybe-color")))
          (func (export "maybe-point") (param "p" (option $point)) (result u32)
            (canon lift (core func $m "maybe-point"))))
        """;

    private sealed class Imports : NamesImports
    {
        public override Host.Color GetColor() => Host.Color.Green;
        public override Host.Permission GetPermission() => Host.Permission.Read | Host.Permission.Write;
        public override Host.Shape GetShape() => Host.Shape.Line;
        public override Rune Echo(Rune c) => c;
    }

    private static void Repeat(Action<NamesExports> call)
    {
        using var engine = new Engine();
        using var linker = new Linker(engine);
        linker.Define(new Imports());
        using var component = Component.Compile(engine, Encoding.UTF8.GetBytes(Wat));
        using var store = new Store(engine);
        var exports = new NamesExports(store.GetComponentInstance(component, linker), store);
        for (var i = 0; i < Calls; i++)
            call(exports);
    }

    [Fact]
    public void AnEnumIsReturnedAgainAndAgain() => Repeat(e => Assert.Equal(1u, e.Color()));

    [Fact]
    public void FlagsAreReturnedAgainAndAgain() => Repeat(e => Assert.Equal(3u, e.Permission()));

    [Fact]
    public void AVariantWithoutPayloadIsReturnedAgainAndAgain() => Repeat(e => Assert.Equal(1u, e.Shape()));

    [Fact]
    public void AnEnumInAnOptionIsPassedAgainAndAgain() => Repeat(e => Assert.Equal(1u, e.MaybeColor(Host.Color.Green)));

    [Fact]
    public void ARecordInAnOptionIsPassedAgainAndAgain()
        => Repeat(e => Assert.Equal(7u, e.MaybePoint(new Host.Point { X = 3, Y = 4 })));

    [Theory]
    [InlineData('a')]
    [InlineData(0x20AC)]
    [InlineData(0x1F600)]
    [InlineData(0x10FFFF)]
    public void AnyCharGoesToTheGuestAndBack(int codePoint)
        => Repeat(e => Assert.Equal(new Rune(codePoint), e.EchoChar(new Rune(codePoint))));
}
