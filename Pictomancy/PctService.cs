global using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;
using KamiToolKit;
using KamiToolKit.Overlay.UiOverlay;
using Pictomancy.DXDraw;
using Pictomancy.VfxDraw;

namespace Pictomancy;

public class PctService
{
    [PluginService] internal static IDalamudPluginInterface PluginInterface { get; private set; }
    [PluginService] internal static IGameGui GameGui { get; private set; }
    [PluginService] internal static ICondition Condition { get; private set; }
    [PluginService] internal static IPluginLog Log { get; private set; }
    [PluginService] internal static ISigScanner SigScanner { get; private set; } = null!;
    [PluginService] internal static IFramework Framework { get; private set; } = null!;
    [PluginService] internal static IGameInteropProvider HookProvider { get; private set; } = null!;

    private static DXRenderer? _dxRenderer;
    private static SceneDepth? _sceneDepth;
    private static SceneInfo? _sceneInfo;
    private static SceneNormal? _sceneNormal;

    private static VfxRenderer? _vfxRenderer;
    private static OverlayController? _overlayController;
    private static PctOverlayNode? _overlayNode;
    public static VfxRenderer VfxRenderer => _vfxRenderer;

    internal static PctDrawList DrawList;
    internal static PctDrawHints Hints;

    private static bool _initialized;
    private static bool _kamiInitialized;
    private static bool _vfxFrameworkSubscribed;

    /// <summary>
    /// Initialize Pictomancy. Returns a disposable handle; hold it for your plugin's lifetime and dispose it on plugin shutdown.
    /// Throws if called while a previous initialization is still alive (dispose the prior handle first).
    /// </summary>
    public static PctContext Initialize(IDalamudPluginInterface pluginInterface, PctOptions? options = null)
    {
        if (_initialized)
            throw new InvalidOperationException("Pictomancy is already initialized. Dispose the existing PctContext before calling Initialize again.");

        options ??= new PctOptions();
        pluginInterface.Create<PctService>();
        _initialized = true;

        if (options.EnableDxRenderer)
        {
            if (options.EnableKtkOutput)
            {
                KamiToolKitLibrary.Initialize(pluginInterface, "PctOverlay");
                _kamiInitialized = true;
                Framework.RunOnFrameworkThread(() =>
                {
                    _overlayController = new();
                    _overlayNode = new();
                    _overlayController.AddNode(_overlayNode);
                });
            }

            _dxRenderer = new(options);
            _sceneDepth = new();
            _sceneInfo = new();
            _sceneNormal = new();
        }

        if (options.EnableVfxRenderer)
        {
            _vfxRenderer = new();
            VfxFunctions.Initialize();
            Framework.Update += Update;
            _vfxFrameworkSubscribed = true;
        }

        return new PctContext();
    }

    /// <summary>
    /// Backwards-compatible static dispose. Prefer disposing the handle returned by <see cref="Initialize"/>.
    /// </summary>
    public static void Dispose() => DisposeInternal();

    internal static void DisposeInternal()
    {
        if (!_initialized) return;
        _initialized = false;

        _overlayController?.Dispose();
        _overlayController = null;
        if (_kamiInitialized)
        {
            KamiToolKitLibrary.Dispose();
            _kamiInitialized = false;
        }
        _dxRenderer?.Dispose();
        _dxRenderer = null;
        _sceneDepth?.Dispose();
        _sceneDepth = null;
        _sceneInfo?.Dispose();
        _sceneInfo = null;
        _sceneNormal?.Dispose();
        _sceneNormal = null;
        _vfxRenderer?.Dispose();
        _vfxRenderer = null;
        if (_vfxFrameworkSubscribed)
        {
            Framework.Update -= Update;
            _vfxFrameworkSubscribed = false;
        }
    }

    internal static void Update(IFramework framework)
    {
        _vfxRenderer?.Update();
    }

    /// <summary>
    /// Helper for getting the current drawlist so it does not need to be passed around.
    /// Must be called within the scope of Draw().
    /// </summary>
    /// <returns>Current drawlist.</returns>
    /// <exception cref="InvalidOperationException">Throws when called before Draw()</exception>
    public static PctDrawList GetDrawList()
    {
        if (DrawList == null)
        {
            throw new InvalidOperationException("GetDrawList called without Draw");
        }
        return DrawList;
    }

    /// <summary>
    /// Begin drawing. Returns nullptr if drawing in unavailable.
    /// </summary>
    /// <param name="imguidrawlist">Optional ImGui drawlist. If unspecified, the background drawlist is used.</param>
    /// <param name="hints">Optional rendering hints. If unspecified, default hints are used.</param>
    /// <returns>Returns nullptr if drawing in unavailable.</returns>
    public static PctDrawList? Draw(ImDrawListPtr? imguidrawlist = null, PctDrawHints? hints = null)
    {
        if (_dxRenderer == null) return null;
        Hints = hints ?? new();
        if (!Hints.DrawInCutscene && IsInCutscene()) return null;
        if (!Hints.DrawWhenFaded && IsFaded()) return null;

        return DrawList = new PctDrawList(
            imguidrawlist,
            _dxRenderer,
            _sceneDepth,
            _sceneInfo,
            _sceneNormal,
            _overlayNode,
            Hints.DefaultParams
        );
    }

    private static bool IsInCutscene()
    {
        return Condition[ConditionFlag.OccupiedInCutSceneEvent] || Condition[ConditionFlag.WatchingCutscene78];
    }

    private unsafe static bool IsFaded()
    {
        var fadeMiddleWidget = (AtkUnitBase*)GameGui.GetAddonByName("FadeMiddle").Address;
        var fadeBlackWidget = (AtkUnitBase*)GameGui.GetAddonByName("FadeBlack").Address;
        return fadeMiddleWidget != null && fadeMiddleWidget->IsVisible ||
            fadeBlackWidget != null && fadeBlackWidget->IsVisible;
    }

    /// <summary>
    /// Debug accessors for inspecting Pictomancy's internal state. Intended for diagnostic UIs only;
    /// the exposed handles point into render-thread-managed textures and are unstable across frames.
    /// </summary>
    public static class Debug
    {
        /// <summary>Pre-UI backbuffer snapshot captured by <see cref="UIMask.BackbufferSubtraction"/>; <c>null</c> if no snapshot has been taken yet.</summary>
        public static nint? UIMaskSnapshotHandle => _dxRenderer?.UIMaskCapture?.SnapshotSRV?.NativePointer;
        public static (int Width, int Height)? UIMaskSnapshotSize
        {
            get
            {
                var t = _dxRenderer?.UIMaskCapture?.Snapshot;
                return t == null ? null : (t.Description.Width, t.Description.Height);
            }
        }

        /// <summary>Post-UI backbuffer copy used as the "with UI" input to the diff shader; only populated after <c>BuildMask</c> has run at least once.</summary>
        public static nint? UIMaskBackbufferCopyHandle => _dxRenderer?.UIMaskCapture?.BackbufferCopySRV?.NativePointer;
        public static (int Width, int Height)? UIMaskBackbufferCopySize
        {
            get
            {
                var t = _dxRenderer?.UIMaskCapture?.BackbufferCopy;
                return t == null ? null : (t.Description.Width, t.Description.Height);
            }
        }

        /// <summary>Final mask produced by the diff shader.</summary>
        public static nint? UIMaskHandle => _dxRenderer?.UIMaskCapture?.MaskSRV?.NativePointer;
    }
}
