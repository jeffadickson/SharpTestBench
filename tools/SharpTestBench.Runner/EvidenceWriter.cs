using System.Text.Json;

internal static class EvidenceWriter
{
    internal static void Write<T>(string path, T evidence)
    {
        var typeInfo = EvidenceJsonContext.Default.Options.GetTypeInfo<T>();
        var data = JsonSerializer.SerializeToUtf8Bytes(evidence, typeInfo);
        WriteBytes(path, data);
    }

    internal static void Write(string path, JsonElement evidence)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true })) evidence.WriteTo(writer);
        WriteBytes(path, buffer.ToArray());
    }

    static void WriteBytes(string path, byte[] data)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, ".evidence-" + Guid.NewGuid().ToString("N") + ".tmp");
        if (Directory.Exists(path)) throw new InvalidDataException("Evidence target is a directory.");
        if (data.Length > JsonInput.MaximumBytes) throw new InvalidDataException("Evidence exceeds the JSON output limit.");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
