using PingForge.Core;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Переезд с прежних имён: служба, каналы и папка данных называются именем программы, а прежние
/// имена живут только для обновления и не теряют данные человека.
/// </summary>
/// <remarks>
/// Проверки идут на временных каталогах, а не на настоящем `%ProgramData%`: тест, который трогает
/// данные машины сборки, — это тест, который однажды испортит чужой журнал изменений.
/// </remarks>
public sealed class ProductIdentityTests
{
    [Fact]
    public void Наружные_имена_называются_именем_программы()
    {
        Assert.Equal("CustomTweakByDoxaiz", ProductIdentity.ServiceName);
        Assert.Equal("CustomTweakByDoxaiz", ProductIdentity.DataFolderName);
        Assert.Equal("CustomTweakByDoxaiz.Engine.v1", ProductIdentity.PipeName);
        Assert.Equal("CustomTweakByDoxaiz.Engine.ReadOnly.v1", ProductIdentity.ReadOnlyPipeName);
        Assert.EndsWith(ProductIdentity.DataFolderName, ProductIdentity.DataDirectory, StringComparison.Ordinal);
    }

    [Fact]
    public void Прежние_имена_остались_только_для_переезда()
    {
        Assert.Equal("PingForge", ProductIdentity.LegacyServiceName);
        Assert.Equal("PingForge", ProductIdentity.LegacyDataFolderName);
        Assert.Equal("PingForge.Engine.v1", ProductIdentity.LegacyPipeName);
        Assert.Equal("PingForge.Engine.ReadOnly.v1", ProductIdentity.LegacyReadOnlyPipeName);

        // Новое и прежнее не должны совпасть: иначе «переезд» некуда делать, а окно не найдёт службу.
        Assert.NotEqual(ProductIdentity.ServiceName, ProductIdentity.LegacyServiceName);
        Assert.NotEqual(ProductIdentity.PipeName, ProductIdentity.LegacyPipeName);
        Assert.NotEqual(ProductIdentity.DataDirectory, ProductIdentity.LegacyDataDirectory);
    }

    [Fact]
    public void Прежняя_папка_переезжает_со_всем_содержимым()
    {
        using var temp = new TempTree();
        string legacy = Path.Combine(temp.Root, "PingForge");
        string target = Path.Combine(temp.Root, "CustomTweakByDoxaiz");
        Directory.CreateDirectory(Path.Combine(legacy, "crash"));
        File.WriteAllText(Path.Combine(legacy, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(legacy, "pingforge.db"), "база");
        File.WriteAllText(Path.Combine(legacy, "crash", "report.txt"), "отчёт");

        var notes = new List<string>();
        string result = ProductIdentity.EnsureDataDirectory(target, legacy, notes.Add);

        Assert.Equal(target, result);
        Assert.True(File.Exists(Path.Combine(target, "settings.json")));
        Assert.True(File.Exists(Path.Combine(target, "pingforge.db")));
        Assert.True(File.Exists(Path.Combine(target, "crash", "report.txt")));
        Assert.False(Directory.Exists(legacy), "прежняя папка должна исчезнуть после переноса на месте");
        Assert.Contains(notes, note => note.Contains("переименован", StringComparison.Ordinal));
    }

    [Fact]
    public void Если_новая_папка_уже_есть_прежняя_не_трогается()
    {
        using var temp = new TempTree();
        string legacy = Path.Combine(temp.Root, "PingForge");
        string target = Path.Combine(temp.Root, "CustomTweakByDoxaiz");
        Directory.CreateDirectory(legacy);
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(legacy, "pingforge.db"), "старая база");
        File.WriteAllText(Path.Combine(target, "pingforge.db"), "новая база");

        string result = ProductIdentity.EnsureDataDirectory(target, legacy);

        Assert.Equal(target, result);
        Assert.Equal("новая база", File.ReadAllText(Path.Combine(target, "pingforge.db")));
        Assert.Equal("старая база", File.ReadAllText(Path.Combine(legacy, "pingforge.db")));
    }

    [Fact]
    public void Если_обеих_папок_нет_создаётся_новая()
    {
        using var temp = new TempTree();
        string legacy = Path.Combine(temp.Root, "PingForge");
        string target = Path.Combine(temp.Root, "CustomTweakByDoxaiz");

        string result = ProductIdentity.EnsureDataDirectory(target, legacy);

        Assert.Equal(target, result);
        Assert.True(Directory.Exists(target));
        Assert.False(Directory.Exists(legacy));
    }

    /// <summary>Временный каталог, который убирает за собой даже при упавшей проверке.</summary>
    private sealed class TempTree : IDisposable
    {
        public TempTree()
        {
            Root = Path.Combine(Path.GetTempPath(), "ctd-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch (IOException)
            {
                // Не убрали — не повод валить проверку: временный каталог уберёт система.
            }
        }
    }
}
