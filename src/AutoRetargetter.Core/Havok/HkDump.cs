using System.Collections;
using System.Text;
using Havoc.Objects;
using Havoc.Reflection;

namespace AutoRetargetter.Core.Havok;

/// <summary>Prints a Havoc object graph as an indented tree (for inspecting files).</summary>
public static class HkDump
{
    public static void Write(IHkObject root, TextWriter output, int maxArrayItems = 8)
    {
        var visited = new HashSet<IHkObject>(ReferenceEqualityComparer.Instance);
        WriteObject(root, output, 0, maxArrayItems, visited);
    }

    private static void WriteObject(IHkObject obj, TextWriter output, int depth, int maxArrayItems, HashSet<IHkObject> visited)
    {
        string indent = new string(' ', depth * 2);
        switch (obj)
        {
            case null:
                output.WriteLine($"{indent}null");
                return;

            case HkPtr ptr:
                if (ptr.Value == null)
                {
                    output.WriteLine($"{indent}ptr -> null");
                    return;
                }
                if (!visited.Add(ptr.Value))
                {
                    output.WriteLine($"{indent}ptr -> (already shown) {ptr.Value.Type?.Name}");
                    return;
                }
                output.WriteLine($"{indent}ptr -> {ptr.Value.Type?.Name}");
                WriteObject(ptr.Value, output, depth + 1, maxArrayItems, visited);
                return;

            case HkClass cls:
                foreach (var (field, value) in cls.Value)
                {
                    if (IsLeaf(value))
                    {
                        output.WriteLine($"{indent}{field.Name}: {FormatLeaf(value)}  [{field.Type?.Name}]");
                    }
                    else
                    {
                        output.WriteLine($"{indent}{field.Name}: [{field.Type?.Name}]");
                        WriteObject(value, output, depth + 1, maxArrayItems, visited);
                    }
                }
                return;

            case HkArray arr:
                var items = arr.Value ?? Array.Empty<IHkObject>();
                output.WriteLine($"{indent}array[{items.Count}] of {arr.Type?.SubType?.Name}");
                if (items.Count > 0 && items.All(IsLeaf))
                {
                    var sb = new StringBuilder(indent + "  ");
                    sb.AppendJoin(", ", items.Take(maxArrayItems * 4).Select(FormatLeaf));
                    if (items.Count > maxArrayItems * 4) sb.Append(", ...");
                    output.WriteLine(sb.ToString());
                    return;
                }
                for (int i = 0; i < Math.Min(items.Count, maxArrayItems); i++)
                {
                    output.WriteLine($"{indent}  [{i}]");
                    WriteObject(items[i], output, depth + 2, maxArrayItems, visited);
                }
                if (items.Count > maxArrayItems) output.WriteLine($"{indent}  ...");
                return;

            default:
                output.WriteLine($"{indent}{FormatLeaf(obj)}");
                return;
        }
    }

    private static bool IsLeaf(IHkObject obj) =>
        obj is not (HkClass or HkArray or HkPtr { Value: not null });

    private static string FormatLeaf(IHkObject obj) => obj switch
    {
        null => "null",
        HkPtr { Value: null } => "null",
        HkString s => s.Value == null ? "null" : $"\"{s.Value}\"",
        _ => obj.Value is IEnumerable and not string ? obj.Type?.Name ?? "?" : Convert.ToString(obj.Value, System.Globalization.CultureInfo.InvariantCulture),
    };
}
