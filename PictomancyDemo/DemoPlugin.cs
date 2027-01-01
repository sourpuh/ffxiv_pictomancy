using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Pictomancy;

namespace PictomancyDemo;

public sealed class DemoPlugin : IDalamudPlugin
{
#if DEMO2
    public const string Name = "PictomancyDemo2";
    public const string Title = "Pictomancy Demo 2";
    private const string CommandName = "/pctdemo2";
#else
    public const string Name = "PictomancyDemo";
    public const string Title = "Pictomancy Demo";
    private const string CommandName = "/pctdemo";
#endif

    [PluginService] public static IDalamudPluginInterface PluginInterface { get; private set; } = null!;
    [PluginService] public static ICommandManager CommandManager { get; private set; } = null!;
    [PluginService] public static IClientState ClientState { get; private set; } = null!;
    [PluginService] public static IObjectTable Objects { get; private set; } = null!;
    [PluginService] public static ITargetManager TargetManager { get; private set; } = null!;
    [PluginService] public static IPluginLog Log { get; private set; } = null!;
    [PluginService] public static IGameGui GameGui { get; private set; } = null!;
    [PluginService] public static IDataManager DataManager { get; private set; } = null!;
    [PluginService] internal static ITextureProvider TextureProvider { get; private set; } = null!;

    private readonly WindowSystem _windowSystem = new(Name);
    private DemoWindow? _window;
    private PctContext? _pctCtx;

    public DemoPlugin()
    {
        Log.Information($"[{Name}] ctor: services injected");
        try
        {
            _pctCtx = PctService.Initialize(PluginInterface, new PctOptions());
            Log.Information($"[{Name}] PctService.Initialize OK");
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"[{Name}] PctService.Initialize failed; demo will run without drawing");
        }

        _window = new DemoWindow();
        _windowSystem.AddWindow(_window);

        PluginInterface.UiBuilder.Draw += OnDraw;
        PluginInterface.UiBuilder.OpenMainUi += OpenWindow;
        PluginInterface.UiBuilder.OpenConfigUi += OpenWindow;

        CommandManager.AddHandler(CommandName, new CommandInfo(OnCommand)
        {
            HelpMessage = $"Open the {Title} window.",
        });
    }

    public void Dispose()
    {
        CommandManager.RemoveHandler(CommandName);
        PluginInterface.UiBuilder.Draw -= OnDraw;
        PluginInterface.UiBuilder.OpenMainUi -= OpenWindow;
        PluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;

        _windowSystem.RemoveAllWindows();
        _window?.Dispose();
        _pctCtx?.Dispose();
    }

    private void OnCommand(string command, string args) => OpenWindow();
    private void OpenWindow() { if (_window != null) _window.IsOpen = true; }

    private void OnDraw()
    {
        try
        {
            _windowSystem.Draw();
        }
        catch (Exception ex)
        {
            Log.Error(ex, $"[{Name}] WindowSystem.Draw threw");
        }

        if (_pctCtx != null && _window?.IsOpen == true && _window.WorldDrawEnabled)
        {
            try
            {
                _window.DrawWorld();
            }
            catch (Exception ex)
            {
                Log.Error(ex, $"[{Name}] DrawWorld threw");
                _window.WorldDrawEnabled = false;
            }
        }
    }
}
