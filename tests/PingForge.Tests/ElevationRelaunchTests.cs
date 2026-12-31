using PingForge.App.ViewModels;
using PingForge.Service.Protocol;
using Xunit;

namespace PingForge.Tests;

/// <summary>
/// Кнопка «Перезапустить с правами администратора». Плашка режима просмотра раньше только
/// рассказывала, что делать руками; теперь рядом есть чем это сделать — и отказ называется словами,
/// а не молчанием.
/// </summary>
public sealed class ElevationRelaunchTests
{
    /// <summary>Двойник перезапуска: помнит, звали ли его, и умеет отказывать как Windows.</summary>
    private sealed class FakeRelauncher(bool succeeds, string? problem = null) : IElevationRelauncher
    {
        public int Calls { get; private set; }

        public string? ProblemRu { get; private set; } = problem;

        public bool Relaunch()
        {
            Calls++;
            return succeeds;
        }
    }

    /// <summary>Окно без прав: канал только для чтения — это и есть режим просмотра.</summary>
    private static MainViewModel ReadOnlyWindow(IElevationRelauncher? relauncher) =>
        new(
            new EngineClient(new NamedPipeEngineChannel(EngineProtocol.ReadOnlyPipeName)),
            new FakeDialogs(),
            relauncher: relauncher);

    [Fact]
    public void В_режиме_просмотра_кнопка_перезапуска_доступна_и_зовёт_перезапуск()
    {
        var relauncher = new FakeRelauncher(succeeds: true);
        MainViewModel window = ReadOnlyWindow(relauncher);

        Assert.True(window.IsReadOnlyMode);
        Assert.True(window.CanRestartElevated);
        Assert.True(window.RestartElevatedCommand.CanExecute(null));

        window.RestartElevatedCommand.Execute(null);

        Assert.Equal(1, relauncher.Calls);
        Assert.Contains("Перезапускаю", window.StatusRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Отказ_в_запросе_прав_назван_словами()
    {
        var relauncher = new FakeRelauncher(succeeds: false, problem: "в запросе прав нажато «Нет»");
        MainViewModel window = ReadOnlyWindow(relauncher);

        window.RestartElevatedCommand.Execute(null);

        Assert.Equal(1, relauncher.Calls);
        Assert.Contains("не удался", window.StatusRu, StringComparison.Ordinal);
        Assert.Contains("нажато «Нет»", window.StatusRu, StringComparison.Ordinal);
        Assert.Contains("Запуск от имени администратора", window.StatusRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Без_права_перезапуска_кнопки_нет_и_команда_не_срабатывает()
    {
        // Так собираются тесты и любые окна без возможности перезапуска: кнопка не притворяется живой.
        var relauncher = new FakeRelauncher(succeeds: true);
        MainViewModel window = new(
            new EngineClient(new NamedPipeEngineChannel(EngineProtocol.PipeName)),
            new FakeDialogs(),
            relauncher: relauncher);

        Assert.False(window.IsReadOnlyMode);
        Assert.False(window.CanRestartElevated);
        Assert.False(window.RestartElevatedCommand.CanExecute(null));
    }

    [Fact]
    public void В_режиме_просмотра_большая_кнопка_называется_тем_что_делает()
    {
        // Человек с установленной программой нажимал «Оптимизировать соединение» шестнадцать раз
        // подряд: кнопка называлась работой, а отвечала отказом по правам. Теперь она называет
        // то, что произойдёт: просьбу прав.
        MainViewModel window = ReadOnlyWindow(new FakeRelauncher(succeeds: true));

        Assert.Equal("Запустить от имени администратора", window.ButtonTextRu);

        MainViewModel withRights = new(
            new EngineClient(new NamedPipeEngineChannel(EngineProtocol.PipeName)),
            new FakeDialogs(),
            relauncher: new FakeRelauncher(succeeds: true));

        Assert.Equal("Оптимизировать соединение", withRights.ButtonTextRu);
    }

    [Fact]
    public async Task Нажатие_большой_кнопки_в_режиме_просмотра_просит_права()
    {
        var relauncher = new FakeRelauncher(succeeds: true);
        MainViewModel window = ReadOnlyWindow(relauncher);

        await window.OptimizeCommand.ExecuteAsync();

        Assert.Equal(1, relauncher.Calls);
        Assert.False(window.IsOptimizing);
        Assert.Contains("Перезапускаю с правами администратора", window.StatusRu, StringComparison.Ordinal);
        Assert.Null(window.NoticeTitleRu);
    }

    [Fact]
    public async Task Без_возможности_перезапуска_кнопка_честно_отказывает()
    {
        MainViewModel window = ReadOnlyWindow(relauncher: null);

        await window.OptimizeCommand.ExecuteAsync();

        Assert.False(window.IsOptimizing);
        Assert.Equal("Нужны права администратора", window.NoticeTitleRu);
        Assert.Contains("режиме просмотра", window.StatusRu, StringComparison.Ordinal);
    }

    [Fact]
    public void Плашка_режима_просмотра_содержит_кнопку_перезапуска()
    {
        // Разметку проверяем текстом: кнопка обязана быть привязана к команде из модели представления.
        string xaml = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "checked-OptimizeView.xaml"));

        Assert.Contains("Command=\"{Binding RestartElevatedCommand}\"", xaml, StringComparison.Ordinal);
        Assert.Contains("Перезапустить с правами администратора", xaml, StringComparison.Ordinal);
    }
}
