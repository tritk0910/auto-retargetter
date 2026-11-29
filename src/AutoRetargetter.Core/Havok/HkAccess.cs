using Havoc.Objects;

namespace AutoRetargetter.Core.Havok;

/// <summary>
/// Helpers for reading and editing a Havoc object graph in place.
/// Havoc's reader builds classes from Dictionary and arrays from List / T[],
/// so values can be swapped without rebuilding the whole graph.
/// </summary>
public static class HkAccess
{
    public static IHkObject Field(this HkClass cls, string name)
    {
        foreach (var (field, value) in cls.Value)
            if (field.Name == name)
                return value;
        return null;
    }

    public static void SetField(this HkClass cls, string name, IHkObject value)
    {
        if (cls.Value is not IDictionary<Havoc.Reflection.HkField, IHkObject> dict)
            throw new InvalidOperationException($"Class {cls.Type?.Name} is not editable.");
        var field = dict.Keys.FirstOrDefault(f => f.Name == name)
            ?? throw new KeyNotFoundException($"{cls.Type?.Name} has no field '{name}'.");
        dict[field] = value;
    }

    /// <summary>Follows a pointer field (hkRefPtr / hkRefVariant) to the class it points at.</summary>
    public static HkClass Deref(IHkObject obj) => obj switch
    {
        HkPtr ptr => ptr.Value as HkClass,
        HkClass cls => cls,
        _ => null,
    };

    public static IReadOnlyList<IHkObject> Items(IHkObject obj) =>
        (obj as HkArray)?.Value ?? Array.Empty<IHkObject>();

    public static IList<IHkObject> EditableItems(IHkObject obj)
    {
        if (obj is not HkArray arr || arr.Value is not IList<IHkObject> list || list.IsReadOnly && list is not IHkObject[])
            throw new InvalidOperationException($"Array {obj?.Type?.Name} is not editable.");
        return list;
    }

    public static string String(IHkObject obj) => (obj as HkString)?.Value;

    public static float Float(IHkObject o) => o switch
    {
        HkSingle s => s.Value,
        HkDouble d => (float)d.Value,
        HkHalf h => (float)h.Value,
        _ => 0f,
    };

    public static int Int(IHkObject o) => o switch
    {
        HkInt32 i => i.Value,
        HkUInt32 u => (int)u.Value,
        HkInt16 s => s.Value,
        HkUInt16 us => us.Value,
        HkByte b => b.Value,
        HkSByte sb => sb.Value,
        HkInt64 l => (int)l.Value,
        HkUInt64 ul => (int)ul.Value,
        _ => throw new InvalidDataException($"Expected an integer, got {o?.Type?.Name}."),
    };

    public static float[] Floats(IHkObject vec) =>
        Items(vec).Select(x => x switch
        {
            HkSingle s => s.Value,
            HkDouble d => (float)d.Value,
            HkHalf h => (float)h.Value,
            _ => 0f,
        }).ToArray();

    public static void SetFloat(IList<IHkObject> vec, int index, float value)
    {
        var old = vec[index];
        vec[index] = old switch
        {
            HkSingle s => new HkSingle(s.Type, value),
            HkDouble d => new HkDouble(d.Type, value),
            _ => throw new InvalidOperationException($"Unexpected vector element {old?.Type?.Name}."),
        };
    }

    /// <summary>Finds every class of the given type name reachable from <paramref name="root"/>.</summary>
    public static List<HkClass> FindAll(IHkObject root, string typeName)
    {
        var found = new List<HkClass>();
        var visited = new HashSet<IHkObject>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<IHkObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var obj = stack.Pop();
            if (obj == null || !visited.Add(obj))
                continue;
            switch (obj)
            {
                case HkPtr ptr:
                    stack.Push(ptr.Value);
                    break;
                case HkArray arr:
                    foreach (var item in arr.Value ?? Array.Empty<IHkObject>())
                        stack.Push(item);
                    break;
                case HkClass cls:
                    if (IsOfType(cls.Type, typeName))
                        found.Add(cls);
                    foreach (var value in cls.Value.Values)
                        stack.Push(value);
                    break;
            }
        }
        return found;
    }

    public static bool IsOfType(Havoc.Reflection.HkType type, string typeName)
    {
        for (var t = type; t != null; t = t.ParentType)
            if (t.Name == typeName)
                return true;
        return false;
    }
}
