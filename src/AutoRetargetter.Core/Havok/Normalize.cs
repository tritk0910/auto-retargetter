using Havoc.Objects;

namespace AutoRetargetter.Core.Havok;

/// <summary>
/// Brings converted animation files into the shape of FromSoftware's own Sekiro animations:
/// one "Animation Container" variant, no embedded skeleton, and the binding pointing at the
/// same animation object as the container. Files exported by other tools (e.g. converted from
/// a newer Havok) can carry an empty "Resource Data" variant, a copy of the skeleton and a
/// duplicated animation. Those load at startup but are not what the game's reload path sees
/// in vanilla files, and the extra types prevent referencing the compendium.
/// </summary>
public static class Normalize
{
    /// <summary>Applies the clean-up in place and returns a short description of each change.</summary>
    public static List<string> ToVanillaLayout(IHkObject root)
    {
        var changes = new List<string>();
        if (root is not HkClass rootClass || rootClass.Field("namedVariants") is not HkArray variantsArray)
            return changes;

        // 1. Drop empty hkMemoryResourceContainer variants (only if something else remains).
        var variants = HkAccess.EditableItems(variantsArray);
        for (int i = variants.Count - 1; i >= 0 && variants.Count > 1; i--)
        {
            var variant = (HkClass)variants[i];
            if (HkAccess.String(variant.Field("className")) != "hkMemoryResourceContainer") continue;
            var resource = HkAccess.Deref(variant.Field("variant"));
            if (resource != null && (HkAccess.Items(resource.Field("resourceHandles")).Count > 0 ||
                                     HkAccess.Items(resource.Field("children")).Count > 0))
                continue;
            variants.RemoveAt(i);
            changes.Add("removed empty 'Resource Data' variant");
        }

        foreach (var container in HkAccess.FindAll(root, "hkaAnimationContainer"))
        {
            var animations = HkAccess.Items(container.Field("animations"));
            if (animations.Count == 0) continue;

            // 2. Animation files don't carry the skeleton; the character's skeleton.hkx is used.
            // (Havoc gives empty arrays a null Value, so always go through HkAccess.Items.)
            if (container.Field("skeletons") is HkArray skeletons && HkAccess.Items(skeletons).Count > 0)
            {
                container.SetField("skeletons", new HkArray(skeletons.Type, new List<IHkObject>()));
                changes.Add("removed embedded skeleton");
            }

            // 3. Point each binding at the container's animation instead of a duplicate copy.
            var bindings = HkAccess.Items(container.Field("bindings"));
            if (animations.Count == 1 && bindings.Count == 1 &&
                HkAccess.Deref(bindings[0]) is HkClass binding &&
                animations[0] is HkPtr animPtr && binding.Field("animation") is HkPtr bindingPtr &&
                !ReferenceEquals(bindingPtr.Value, animPtr.Value) &&
                bindingPtr.Value?.Type == animPtr.Value?.Type)
            {
                binding.SetField("animation", new HkPtr(bindingPtr.Type, animPtr.Value));
                changes.Add("merged duplicated animation copy");
            }
        }
        return changes;
    }
}
