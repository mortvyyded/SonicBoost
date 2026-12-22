using Microsoft.Win32;
using SonicBoost.Core.Backup;
using Xunit;

namespace SonicBoost.Tests;

public class BackupServiceTests
{
    private const string Path = @"HKCU\Software\SonicBoost\Tests";

    [Fact]
    public void RegistryRevertRestoresOriginalValueAndKind()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "Telemetry", RegistryValueKind.DWord, 3);
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "Telemetry", RegistryValueKind.DWord, 0);
        registry.Write(Path, "Telemetry", RegistryValueKind.DWord, 0);

        var result = service.RevertRegistryValue(Path, "Telemetry");

        Assert.Equal(RestoreStatus.Restored, result.Status);
        var restored = registry.Read(Path, "Telemetry");
        Assert.Equal(RegistryValueKind.DWord, restored.Kind);
        Assert.Equal(3, restored.Value);
        Assert.Equal(0, service.BackupCount);
    }

    [Fact]
    public void ReregisteringBeforeMutationStillStoresOriginalValue()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "Value", RegistryValueKind.DWord, 7);
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "Value", RegistryValueKind.DWord, 0);
        registry.Write(Path, "Value", RegistryValueKind.DWord, 0);
        service.BackupRegistryValue(Path, "Value", RegistryValueKind.DWord, 0);
        Assert.Equal(RestoreStatus.Restored, service.RevertRegistryValue(Path, "Value").Status);
        Assert.Equal(7, registry.Read(Path, "Value").Value);
    }

    [Fact]
    public void MissingOriginalValueIsDeletedOnRevert()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "WasAbsent", RegistryValueKind.DWord, 1);
        registry.Write(Path, "WasAbsent", RegistryValueKind.DWord, 1);

        Assert.Equal(RestoreStatus.Restored, service.RevertRegistryValue(Path, "WasAbsent").Status);
        Assert.False(registry.Read(Path, "WasAbsent").Exists);
    }

    [Fact]
    public void ExternalChangeCausesConflictAndIsNotOverwritten()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "Value", RegistryValueKind.DWord, 2);
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "Value", RegistryValueKind.DWord, 0);
        registry.Write(Path, "Value", RegistryValueKind.DWord, 1); // someone else changed it

        var result = service.RevertRegistryValue(Path, "Value");

        Assert.Equal(RestoreStatus.Conflict, result.Status);
        Assert.Equal(1, registry.Read(Path, "Value").Value);
        Assert.Equal(1, service.BackupCount);
        Assert.Throws<BackupConflictException>(
            () => service.BackupRegistryValue(Path, "Value", RegistryValueKind.DWord, 0));
    }

    [Fact]
    public void RefreshAppliedValueTracksActualResultOfSystemTool()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "NameServer", RegistryValueKind.String, "9.9.9.9");
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "NameServer", RegistryValueKind.String, "1.1.1.1");
        registry.Write(Path, "NameServer", RegistryValueKind.String, "1.1.1.1,8.8.8.8");
        service.RefreshRegistryAppliedValue(Path, "NameServer");
        Assert.Equal(1, service.BackupCount);
        Assert.NotEqual(RestoreStatus.Conflict, service.RevertRegistryValue(Path, "NameServer").Status);
        Assert.Equal("9.9.9.9", registry.Read(Path, "NameServer").Value);
    }

    [Fact]
    public void RefreshAppliedValueDiscardsBackupWhenToolLeftOriginal()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "NameServer", RegistryValueKind.String, "9.9.9.9");
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "NameServer", RegistryValueKind.String, "1.1.1.1");
        registry.Write(Path, "NameServer", RegistryValueKind.String, "9.9.9.9");
        service.RefreshRegistryAppliedValue(Path, "NameServer");
        Assert.Equal(0, service.BackupCount);
    }

    [Fact]
    public void RestoreAllCountsAndRetainsConflicts()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "A", RegistryValueKind.DWord, 1);
        registry.Write(Path, "B", RegistryValueKind.DWord, 2);
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "A", RegistryValueKind.DWord, 0);
        service.BackupRegistryValue(Path, "B", RegistryValueKind.DWord, 0);
        registry.Write(Path, "A", RegistryValueKind.DWord, 0);
        registry.Write(Path, "B", RegistryValueKind.DWord, 99); // external

        var report = service.RestoreAll();

        Assert.Equal(1, report.Restored);
        Assert.Equal(1, report.Conflicts);
        Assert.False(report.FullyResolved);
        Assert.Equal(1, registry.Read(Path, "A").Value);
        Assert.Equal(99, registry.Read(Path, "B").Value);
        Assert.Equal(1, service.BackupCount);
    }

    [Fact]
    public void HostsRestoreIsByteExactAndConflictSafe()
    {
        using var temp = new TempDirectory();
        var hosts = System.IO.Path.Combine(temp.Path, "hosts");
        var original = new byte[] { 0xEF, 0xBB, 0xBF, (byte)'1', (byte)'2', (byte)'7', (byte)'.', (byte)'0', (byte)'.', (byte)'0', (byte)'.', (byte)'1' };
        var applied = original.Concat("\n0.0.0.0 telemetry.example\n"u8.ToArray()).ToArray();
        File.WriteAllBytes(hosts, original);
        var service = BackupService.OpenAt(System.IO.Path.Combine(temp.Path, "backups"), new FakeRegistryValueStore());
        service.PrepareHostsChange(hosts, original, applied);
        File.WriteAllBytes(hosts, applied);

        var result = service.RevertHosts();

        Assert.Equal(RestoreStatus.Restored, result.Status);
        Assert.Equal(original, File.ReadAllBytes(hosts));
        Assert.Equal(0, service.BackupCount);
    }

    [Fact]
    public void HostsExternalEditIsNotOverwritten()
    {
        using var temp = new TempDirectory();
        var hosts = System.IO.Path.Combine(temp.Path, "hosts");
        var original = "127.0.0.1 localhost\n"u8.ToArray();
        var applied = original.Concat("0.0.0.0 example\n"u8.ToArray()).ToArray();
        File.WriteAllBytes(hosts, applied);
        var service = BackupService.OpenAt(System.IO.Path.Combine(temp.Path, "backups"), new FakeRegistryValueStore());
        service.PrepareHostsChange(hosts, original, applied);
        var external = "127.0.0.1 localhost\n10.0.0.1 my-server\n"u8.ToArray();
        File.WriteAllBytes(hosts, external);

        Assert.Equal(RestoreStatus.Conflict, service.RevertHosts().Status);
        Assert.Equal(external, File.ReadAllBytes(hosts));
    }

    [Fact]
    public void StatePersistsAcrossReopenWithSchemaVersionTwo()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "A", RegistryValueKind.DWord, 5);
        var first = BackupService.OpenAt(temp.Path, registry);
        first.BackupRegistryValue(Path, "A", RegistryValueKind.DWord, 0);
        Assert.Contains("\"SchemaVersion\": 2", File.ReadAllText(first.StateFilePath));

        var reopened = BackupService.OpenAt(temp.Path, registry);

        Assert.True(reopened.IsHealthy);
        Assert.Equal(1, reopened.BackupCount);
        registry.Write(Path, "A", RegistryValueKind.DWord, 0);
        Assert.Equal(RestoreStatus.Restored, reopened.RevertRegistryValue(Path, "A").Status);
        Assert.Equal(5, registry.Read(Path, "A").Value);
    }

    [Fact]
    public void CorruptedStateFailsClosedForMutations()
    {
        using var temp = new TempDirectory();
        File.WriteAllText(System.IO.Path.Combine(temp.Path, "state.json"), "{ not json");
        var service = BackupService.OpenAt(temp.Path, new FakeRegistryValueStore());

        Assert.False(service.IsHealthy);
        Assert.NotNull(service.StateError);
        Assert.Throws<BackupConflictException>(
            () => service.BackupRegistryValue(Path, "A", RegistryValueKind.DWord, 1));
    }

    [Fact]
    public void LegacyFlatStateWithoutAppliedValueIsKeptButConflictsOnRestore()
    {
        using var temp = new TempDirectory();
        var legacy = """
        {
          "REG:HKCU\\Software\\SonicBoost\\Tests\\A": {
            "Kind": 0,
            "RegistryPath": "HKCU\\Software\\SonicBoost\\Tests",
            "RegistryKey": "A",
            "OriginalValue": "5",
            "ValueKind": 4,
            "Existed": true
          }
        }
        """;
        File.WriteAllText(System.IO.Path.Combine(temp.Path, "state.json"), legacy);
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "A", RegistryValueKind.DWord, 0);
        var service = BackupService.OpenAt(temp.Path, registry);

        Assert.True(service.IsHealthy);
        Assert.Equal(1, service.BackupCount);
        Assert.Equal(RestoreStatus.Conflict, service.RevertRegistryValue(Path, "A").Status);
        Assert.Equal(0, registry.Read(Path, "A").Value);
    }

    [Fact]
    public void ExportRegIsValidForDwordStringMissingAndMultiString()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        registry.Write(Path, "Num", RegistryValueKind.DWord, 3);
        registry.Write(Path, "Text", RegistryValueKind.String, "hello");
        var service = BackupService.OpenAt(temp.Path, registry);
        service.BackupRegistryValue(Path, "Num", RegistryValueKind.DWord, 0);
        service.BackupRegistryValue(Path, "Text", RegistryValueKind.String, "bye");
        service.BackupRegistryValue(Path, "Missing", RegistryValueKind.DWord, 0);
        var reg = service.ExportRestoreReg();
        Assert.Contains("Windows Registry Editor Version 5.00", reg);
        Assert.Contains("\"Num\"=dword:00000003", reg);
        Assert.Contains("\"Text\"=\"hello\"", reg);
        Assert.Contains("\"Missing\"=-", reg);
    }
}
