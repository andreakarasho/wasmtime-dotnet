using System;
using System.Collections.Generic;
using Wasmtime.Interop;

namespace Wasmtime;

/// <summary>
/// The borrowed resource handles among the arguments of the host functions that are running.
/// Wasmtime refuses the return of a host function while one of them is open, and frees the
/// arguments right after it: so those the function did not read are dropped before it returns.
/// </summary>
internal static unsafe class ComponentBorrowTracker
{
    // Those of a host function within a host function follow those of the outer one.
    [ThreadStatic] private static List<nint>? _open;

    /// <summary>Call before a host function; <see cref="Exit"/> takes what it returns.</summary>
    public static int Enter(wasmtime_component_val* args, int count)
    {
        var open = _open ??= new List<nint>();
        var start = open.Count;
        for (var i = 0; i < count; i++)
        {
            CollectBorrowedResources(ref args[i], open);
        }

        return start;
    }

    /// <summary>Call when the handle was converted, which closes a borrow.</summary>
    public static void Closed(wasmtime_component_resource_any_t* resource)
    {
        var index = _open?.LastIndexOf((nint)resource) ?? -1;
        if (index >= 0)
        {
            _open![index] = 0;
        }
    }

    public static void Exit(wasmtime_context* context, int start)
    {
        var open = _open!;
        for (var i = start; i < open.Count; i++)
        {
            if (open[i] == 0)
            {
                continue;
            }

            var error = WasmtimeSource.wasmtime_component_resource_any_drop(
                context,
                (wasmtime_component_resource_any_t*)open[i]);

            if (error != null)
            {
                WasmtimeSource.wasmtime_error_delete(error);
            }
        }

        open.RemoveRange(start, open.Count - start);
    }

    private static void CollectBorrowedResources(ref wasmtime_component_val val, List<nint> open)
    {
        switch (val.kind)
        {
            case 13: // list
            {
                var list = val.of.list;
                var size = (int)list.size;
                for (var i = 0; i < size; i++)
                {
                    CollectBorrowedResources(ref list.data[i], open);
                }
                break;
            }
            case 14: // record
            {
                var record = val.of.record;
                var size = (int)record.size;
                for (var i = 0; i < size; i++)
                {
                    CollectBorrowedResources(ref record.data[i].val, open);
                }
                break;
            }
            case 15: // tuple
            {
                var tuple = val.of.tuple;
                var size = (int)tuple.size;
                for (var i = 0; i < size; i++)
                {
                    CollectBorrowedResources(ref tuple.data[i], open);
                }
                break;
            }
            case 16: // variant
                if (val.of.variant.val != null)
                {
                    CollectBorrowedResources(ref *val.of.variant.val, open);
                }
                break;
            case 18: // option
                if (val.of.option != null)
                {
                    CollectBorrowedResources(ref *val.of.option, open);
                }
                break;
            case 19: // result
                if (val.of.result.val != null)
                {
                    CollectBorrowedResources(ref *val.of.result.val, open);
                }
                break;
            case 21: // resource
                if (val.of.resource != null &&
                    !WasmtimeSource.wasmtime_component_resource_any_owned(val.of.resource))
                {
                    open.Add((nint)val.of.resource);
                }
                break;
        }
    }
}
