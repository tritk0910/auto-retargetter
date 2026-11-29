using Havoc;
using Havoc.IO.Tagfile.Binary;
using Havoc.Objects;

namespace AutoRetargetter.Core.Havok;

/// <summary>Loading/saving tagfiles and locating animation data. Shared by the CLI and the UI.</summary>
public static class HkFile
{
    public static IHkObject Load(string path, string compendiumPath)
    {
        byte[] compendium = string.IsNullOrEmpty(compendiumPath) ? null : File.ReadAllBytes(compendiumPath);
        return HkBinaryTagfileReader.Read(File.ReadAllBytes(path), compendium);
    }

    /// <summary>Parses a tagfile already in memory; <paramref name="compendium"/> may be null.</summary>
    public static IHkObject Load(byte[] file, byte[] compendium) => HkBinaryTagfileReader.Read(file, compendium);

    /// <summary>Loads a skeleton; retries with the compendium for skeletons that reference one (Sekiro enemies).</summary>
    public static IHkObject LoadSkeleton(string path, string compendium)
    {
        try
        {
            return Load(path, null);
        }
        catch when (!string.IsNullOrEmpty(compendium))
        {
            return Load(path, compendium);
        }
    }

    /// <summary>
    /// Writes a tagfile. With <paramref name="typeReference"/> the file references the compendium
    /// (TCRF section, like FromSoftware's own animations); if that isn't possible it falls back to
    /// embedding the types and returns a warning.
    /// </summary>
    public static string Save(IHkObject root, string path, HkSdkVersion version, HkTypeReference typeReference = null)
    {
        string warning = null;
        byte[] bytes = null;
        if (typeReference != null)
        {
            try
            {
                bytes = Write(root, version, typeReference);
            }
            catch (InvalidDataException ex)
            {
                warning = $"could not reference the compendium ({ex.Message}); types were embedded in the file instead";
            }
        }
        bytes ??= Write(root, version, null);
        File.WriteAllBytes(path, bytes);
        return warning;
    }

    private static byte[] Write(IHkObject root, HkSdkVersion version, HkTypeReference typeReference)
    {
        using var stream = new MemoryStream();
        HkBinaryTagfileWriter.Write(stream, true, root, version, typeReference);
        return stream.ToArray();
    }

    /// <summary>Loads the types and IDs of a .compendium. Uses <paramref name="preferredId"/> if the compendium has it.</summary>
    public static HkTypeReference LoadTypeReference(string compendiumPath, ulong? preferredId)
    {
        var reader = HkBinaryTagfileReader.ReadCompendiums(File.ReadAllBytes(compendiumPath));
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var types = (List<Havoc.Reflection.HkType>)typeof(HkBinaryTagfileReader).GetField("mTypes", flags).GetValue(reader);
        var ids = (List<ulong>)typeof(HkBinaryTagfileReader).GetField("mCompendiumIDs", flags).GetValue(reader);
        if (types == null || ids == null || ids.Count == 0)
            throw new InvalidDataException($"'{Path.GetFileName(compendiumPath)}' has no types or IDs.");
        ulong id = preferredId is ulong p && ids.Contains(p) ? p : ids[^1];
        return new HkTypeReference(types, id);
    }

    /// <summary>Returns the compendium ID a tagfile references (TCRF section), or null if it embeds its types.</summary>
    public static ulong? ReadCompendiumReference(string path) => ReadCompendiumReference(File.ReadAllBytes(path));

    /// <inheritdoc cref="ReadCompendiumReference(string)"/>
    public static ulong? ReadCompendiumReference(byte[] bytes)
    {
        if (bytes.Length < 8 || System.Text.Encoding.ASCII.GetString(bytes, 4, 4) != "TAG0")
            return null;
        int end = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes) & 0x3FFFFFFF);
        for (int off = 8; off + 8 <= Math.Min(end, bytes.Length);)
        {
            int size = (int)(System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(off)) & 0x3FFFFFFF);
            string tag = System.Text.Encoding.ASCII.GetString(bytes, off + 4, 4);
            if (tag == "TCRF" && size >= 16)
                return BitConverter.ToUInt64(bytes, off + 8);
            if (size <= 0) break;
            off += size;
        }
        return null;
    }

    /// <summary>Reads the SDKV section ("20160200") from a binary tagfile header.</summary>
    public static HkSdkVersion ReadSdkVersion(string path)
    {
        var header = new byte[64];
        int length;
        using (var fs = File.OpenRead(path))
            length = fs.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return ReadSdkVersion(header.AsSpan(0, length), Path.GetFileName(path));
    }

    /// <summary>Reads the SDKV section from the start of a tagfile already in memory.</summary>
    public static HkSdkVersion ReadSdkVersion(ReadOnlySpan<byte> file, string nameForError)
    {
        var header = file[..Math.Min(file.Length, 64)];
        for (int i = 0; i + 12 <= header.Length; i++)
        {
            if (header[i] == 'S' && header[i + 1] == 'D' && header[i + 2] == 'K' && header[i + 3] == 'V')
                return new HkSdkVersion(System.Text.Encoding.ASCII.GetString(header.Slice(i + 4, 8)));
        }
        throw new InvalidDataException($"'{nameForError}' is not a Havok binary tagfile (no SDKV section).");
    }

    public static IEnumerable<(HkClass Anim, HkClass Binding)> FindAnimations(IHkObject root)
    {
        var bindings = HkAccess.FindAll(root, "hkaAnimationBinding");
        var anims = HkAccess.FindAll(root, "hkaAnimation");
        if (anims.Count == 0)
            throw new InvalidDataException("No animation found.");
        foreach (var anim in anims)
        {
            var binding = bindings.FirstOrDefault(b => ReferenceEquals(HkAccess.Deref(b.Field("animation")), anim))
                ?? (bindings.Count == 1 ? bindings[0] : null);
            yield return (anim, binding);
        }
    }

    public static short[] TrackToBone(HkClass binding, int numTracks, AutoRetargetter.Core.Skeleton skeleton)
    {
        var indices = binding == null
            ? Array.Empty<short>()
            : HkAccess.Items(binding.Field("transformTrackToBoneIndices")).Select(x => ((HkInt16)x).Value).ToArray();
        if (indices.Length == 0)
            indices = Enumerable.Range(0, numTracks).Select(i => (short)i).ToArray();
        if (indices.Length != numTracks)
            throw new InvalidDataException($"Binding has {indices.Length} entries but the animation has {numTracks} tracks.");

        int maxBone = indices.Max();
        if (maxBone >= skeleton.BoneNames.Length)
        {
            string name = binding != null ? HkAccess.String(binding.Field("originalSkeletonName")) : "?";
            throw new InvalidDataException($"Skeleton mismatch: binding uses bone {maxBone} but the skeleton has {skeleton.BoneNames.Length} bones (animation was made for '{name}').");
        }
        return indices;
    }
}

