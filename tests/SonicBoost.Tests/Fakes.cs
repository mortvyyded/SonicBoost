using Microsoft.Win32;
using SonicBoost.Core.Backup;

namespace SonicBoost.Tests;

internal sealed class FakeRegistryValueStore : IRegistryValueStore
{
    private readonly Dictionary<string, RegistryValueSnapshot> _values = new(StringComparer.OrdinalIgnoreCase);

    private static string Id(string path, string key) => path + "|" + key;

    public RegistryValueSnapshot Read(string path, string key)
        => _values.TryGetValue(Id(path, key), out var snapshot)
            ? snapshot
            : new RegistryValueSnapshot(false, RegistryValueKind.Unknown, null);

    public void Write(string path, string key, RegistryValueKind kind, object value)
        => _values[Id(path, key)] = new RegistryValueSnapshot(true, kind, value);

    public void DeleteValue(string path, string key) => _values.Remove(Id(path, key));
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(
        Environment.CurrentDirectory, ".test-tmp", "sonicboost-tests-" + Guid.NewGuid().ToString("N"));

    public TempDirectory() => Directory.CreateDirectory(Path);

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch { }
    }
}
