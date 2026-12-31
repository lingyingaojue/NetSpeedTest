using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.NET.HostModel.AppHost;
using Microsoft.NET.HostModel.Bundle;

// Inspect the published executable without starting it or touching the user's profile.
try
{
    Verify(args.Single());
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Single-file verification failed: {ex.Message}");
    return 1;
}

static void Verify(string path)
{
    if (!HostWriter.IsBundle(path, out var header))
        throw new InvalidDataException("Missing .NET bundle header.");
    using var file = File.OpenRead(path);
    using (var host = new PEReader(file, PEStreamOptions.LeaveOpen))
        if (host.PEHeaders.CoffHeader.Machine != Machine.Amd64)
            throw new InvalidDataException("Expected a Windows x64 host.");

    // Bundle format v6 (the .NET 8 SDK). Fail closed if a future SDK changes the layout.
    file.Position = header;
    using var reader = new BinaryReader(file);
    if (reader.ReadUInt32() != 6 || reader.ReadUInt32() != 0)
        throw new InvalidDataException("Unsupported bundle format.");
    var count = reader.ReadInt32();
    _ = reader.ReadString(); // Bundle ID
    file.Seek(4 * sizeof(long), SeekOrigin.Current); // deps.json and runtimeconfig.json locations
    if (reader.ReadUInt64() != 0)
        throw new InvalidDataException("Unexpected bundle flags, including legacy extraction mode.");

    var files = new Dictionary<string, (long Offset, int Size)>();
    for (var i = 0; i < count; i++)
    {
        var offset = reader.ReadInt64();
        var size = checked((int)reader.ReadInt64());
        var compressedSize = reader.ReadInt64();
        var type = (FileType)reader.ReadByte();
        var name = reader.ReadString();
        if (type is not (FileType.Assembly or FileType.DepsJson or FileType.RuntimeConfigJson))
            throw new InvalidDataException($"Host extraction before Main: {name} ({type}).");
        if (offset < 0 || size <= 0 || offset > header - size || compressedSize != 0)
            throw new InvalidDataException($"Invalid or compressed bundle entry: {name}.");
        files.Add(name, (offset, size));
    }

    JsonElement ReadJson(string name)
    {
        var entry = files[name];
        file.Position = entry.Offset;
        return JsonSerializer.Deserialize<JsonElement>(reader.ReadBytes(entry.Size));
    }
    var config = ReadJson("NetSpeedTest.runtimeconfig.json").GetProperty("runtimeOptions");
    if (!config.TryGetProperty("includedFrameworks", out var frameworks) || frameworks.GetArrayLength() == 0)
        throw new InvalidDataException("Expected a self-contained runtime.");

    // The single-file host supplies the core runtime. All other native dependencies must be
    // embedded by the app itself, including WPF, SQLite and the chart rendering libraries.
    var deps = ReadJson("NetSpeedTest.deps.json");
    var target = deps.GetProperty("runtimeTarget").GetProperty("name").GetString()!;
    var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    foreach (var library in deps.GetProperty("targets").GetProperty(target).EnumerateObject())
    {
        if (library.Name.StartsWith("runtimepack.Microsoft.NETCore.App.Runtime.", StringComparison.Ordinal)
            || !library.Value.TryGetProperty("native", out var native)) continue;
        foreach (var item in native.EnumerateObject())
            required.Add(Path.GetFileName(item.Name));
    }
    var total = required.Count;
    if (total == 0) throw new InvalidDataException("No native dependencies in deps.json.");

    var app = files["NetSpeedTest.dll"];
    file.Position = app.Offset;
    using var pe = new PEReader(new MemoryStream(reader.ReadBytes(app.Size)));
    var metadata = pe.GetMetadataReader();
    var resources = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
    const string prefix = "NetSpeedTest.Native.";
    foreach (var handle in metadata.ManifestResources)
    {
        var resource = metadata.GetManifestResource(handle);
        var name = metadata.GetString(resource.Name);
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
        var parts = name[prefix.Length..].Split('.', 2);
        if (!resource.Implementation.IsNil || parts.Length != 2 || !required.Remove(parts[1]))
            throw new InvalidDataException($"Unexpected native resource: {name}.");
        var start = checked((int)resource.Offset);
        var size = resources.GetReader(start, sizeof(int)).ReadInt32();
        var bytes = resources.GetContent(start + sizeof(int), size);
        if (size <= 0 || !Convert.ToHexString(SHA256.HashData(bytes.AsSpan())).Equals(parts[0], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Invalid native checksum: {parts[1]}.");
    }
    if (required.Count != 0)
        throw new InvalidDataException($"Missing native resources: {string.Join(", ", required)}.");
    Console.WriteLine($"PASS: win-x64 self-contained, {count} entries, no host extraction, {total} native SHA-256 checks.");
}
