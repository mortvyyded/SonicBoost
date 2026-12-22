using SonicBoost.Core.Gaming;
using SonicBoost.Core.Tweaks;
using SonicBoost.Core.Tweaks.Models;
using System.Text;
using System.Text.Json;
using Xunit;

namespace SonicBoost.Tests;

public sealed class ProfileTransferTests
{
    [Fact]
    public void ExportRoundTripsBuiltInProfilesAndContainsOnlyProfileFields()
    {
        var builtIns = GameProfileCatalog.All();
        var json = GameProfileTransfer.Export(builtIns);
        var parsed = GameProfileTransfer.ParseImport(json, TweakDefinitions.All());
        Assert.Equal(builtIns.Count, parsed.Count);
        for (var i = 0; i < builtIns.Count; i++)
        {
            Assert.Equal(builtIns[i].Id, parsed[i].Id);
            Assert.Equal(builtIns[i].Name, parsed[i].Name);
            Assert.Equal(builtIns[i].Description, parsed[i].Description);
            Assert.Equal(builtIns[i].Note, parsed[i].Note);
            Assert.Equal(builtIns[i].TweakIds, parsed[i].TweakIds);
        }

        using var document = JsonDocument.Parse(json);
        Assert.Equal(["formatVersion", "profiles"],
            document.RootElement.EnumerateObject().Select(p => p.Name).ToArray());
        var expectedFields = new[] { "id", "name", "description", "tweakIds", "note" }.OrderBy(x => x).ToArray();
        foreach (var profile in document.RootElement.GetProperty("profiles").EnumerateArray())
        {
            Assert.Equal(expectedFields,
                profile.EnumerateObject().Select(p => p.Name).OrderBy(x => x).ToArray());
        }
    }

    [Fact]
    public void ImportRejectsUnknownTweak()
    {
        var profile = new GameProfile("custom-test", "Тест", "Проверка.", ["not-a-real-tweak"], "");
        var json = GameProfileTransfer.Export([profile]);
        var error = Assert.Throws<InvalidDataException>(() => GameProfileTransfer.ParseImport(json, TweakDefinitions.All()));
        Assert.Contains("неизвестная настройка", error.Message);
    }

    [Fact]
    public void ImportRejectsAdvancedTweak()
    {
        var catalog = TweakDefinitions.All();
        var advanced = catalog.First(t => t.Risk == TweakRisk.Advanced);
        var profile = new GameProfile("custom-advanced", "Тест", "Проверка.", [advanced.Id], "");
        var json = GameProfileTransfer.Export([profile]);
        var error = Assert.Throws<InvalidDataException>(() => GameProfileTransfer.ParseImport(json, catalog));
        Assert.Contains("расширенная", error.Message);
    }

    [Fact]
    public void ImportRejectsUnsupportedFormatAndUnknownProperties()
    {
        var json = GameProfileTransfer.Export(GameProfileCatalog.All());
        var future = json.Replace("\"formatVersion\": 1", "\"formatVersion\": 999");
        var versionError = Assert.Throws<InvalidDataException>(() => GameProfileTransfer.ParseImport(future, TweakDefinitions.All()));
        Assert.Contains("версия формата 1", versionError.Message);

        var withBackup = """
            {
              "formatVersion": 1,
              "profiles": [
                { "id": "x", "name": "X", "description": "D", "tweakIds": ["game_mode"], "note": "", "machineBackup": true }
              ]
            }
            """;
        var fieldError = Assert.Throws<InvalidDataException>(() => GameProfileTransfer.ParseImport(withBackup, TweakDefinitions.All()));
        Assert.Contains("корректным JSON", fieldError.Message);
    }

    [Fact]
    public void StorePersistsValidatedProfilesAtomicallyAndRejectsCorruptFile()
    {
        using var temp = new TempDirectory();
        var directory = temp.Path;
        var catalog = TweakDefinitions.All();
        var store = new GameProfileStore(directory);
        Assert.Empty(store.Load(catalog));
        var custom = new List<GameProfile>
        {
            new("my-quiet", "Тихий ПК", "Пользовательский профиль.", ["disable_animations", "disable_widgets"], "Только для теста.")
        };
        store.Save(custom, catalog);
        Assert.Single(Directory.GetFiles(directory));
        var loaded = store.Load(catalog);
        Assert.Equal("my-quiet", Assert.Single(loaded).Id);
        Assert.Equal(custom[0].TweakIds, loaded[0].TweakIds);
        File.WriteAllText(store.FilePath, "{ broken", Encoding.UTF8);
        Assert.Throws<InvalidDataException>(() => store.Load(catalog));
    }
}
