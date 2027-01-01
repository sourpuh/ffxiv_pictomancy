using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using FFXIVClientStructs.Interop;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using System.Diagnostics;
using System.Runtime.InteropServices;
using AtkServer = FFXIVClientStructs.FFXIV.Component.GUI.AtkServer;
using GameFramework = FFXIVClientStructs.FFXIV.Client.System.Framework.Framework;
using PixelShader = SharpDX.Direct3D11.PixelShader;
using VertexShader = SharpDX.Direct3D11.VertexShader;

namespace Pictomancy.DXDraw;

internal enum ClearStatus
{
    NotCleared,
    ClearedByThis,
    ClearedByOther,
}

// Clears the backbuffer alpha right immediately before the UI draws so it holds only UI alpha.
// This fixes the following behaviors:
//  - With 100% 3d resolution, the backbuffer alpha contains some VFX alpha. In O8S, dust mote sprites are masked which looks terrible.
//  - With scaled 3d resolution, the backbuffer alpha contains bits of the 3d scene which dims all drawing.
// There are no known negative side effects of doing this, and there are positive side effects for any other plugin using the backbuffer alpha to mask UI.
internal unsafe class BackbufferAlphaClear : IDisposable
{
    // Front of the UI band: after the scene, before nameplates (0xCE000001+) and the rest of the UI (0xE8...).
    private const uint SortKey = 0xCE00_0000;

    // Kernel commands older than this were dropped without running and their memory was reused.
    private const ulong MaxFramesInFlight = 2;

    // Shared by every plugin using Pictomancy so only one clears per frame
    private const string SharedKey = "Pictomancy.ClearAlpha.v1";

    private delegate void AtkServerDrawDelegate(AtkServer* self, bool a2);

    private static BackbufferAlphaClear? _instance;

    private readonly Hook<AtkServerDrawDelegate> _drawHook;
    private readonly long[] _lastClearedFrame;
    private readonly RenderContext _ctx = new();
    private readonly VertexShader _vs;
    private readonly PixelShader _ps;
    private readonly BlendState _blend;
    private readonly RasterizerState _rs;
    private readonly object _gate = new();
    private readonly Dictionary<ulong, nint> _inFlight = new();
    private ulong _nextSeq = 1;
    private bool _disposed;
    private int _activeCallbacks;
    private long _requestedUntil = -1;
    private long _lastClaimedFrame = -1;

    public BackbufferAlphaClear()
    {
        var shader = """
            float4 vs(uint id : SV_VertexID) : SV_POSITION
            {
                float2 uv = float2((id << 1) & 2, id & 2);
                return float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
            }

            float4 ps() : SV_TARGET
            {
                return 0;
            }
            """;
        var vs = ShaderBytecode.Compile(shader, "vs", "vs_5_0");
        if (vs.HasErrors || vs.Bytecode == null)
            throw new InvalidOperationException($"BackbufferAlphaClear VS compile failed:\n{vs.Message}");
        PctService.Log.Debug($"BackbufferAlphaClear VS compile: {vs.Message}");
        _vs = new(_ctx.Device, vs.Bytecode);

        var ps = ShaderBytecode.Compile(shader, "ps", "ps_5_0");
        if (ps.HasErrors || ps.Bytecode == null)
            throw new InvalidOperationException($"BackbufferAlphaClear PS compile failed:\n{ps.Message}");
        PctService.Log.Debug($"BackbufferAlphaClear PS compile: {ps.Message}");
        _ps = new(_ctx.Device, ps.Bytecode);

        var blendDesc = BlendStateDescription.Default();
        blendDesc.RenderTarget[0].RenderTargetWriteMask = ColorWriteMaskFlags.Alpha;
        _blend = new(_ctx.Device, blendDesc);

        var rsDesc = RasterizerStateDescription.Default();
        rsDesc.CullMode = CullMode.None;
        _rs = new(_ctx.Device, rsDesc);

        _drawHook = PctService.HookProvider.HookFromAddress<AtkServerDrawDelegate>(AtkServer.Addresses.Draw.Value, AtkServerDrawDetour);
        _lastClearedFrame = PctService.PluginInterface.GetOrCreateData(SharedKey, () => new long[1]);
        _ = NativeNoOp.Pointer;
        _drawHook.Enable();
        _instance = this;
    }

    // Requested every frame the mask is used; lapses when it stops being requested
    public void Request() => _requestedUntil = CurrentFrame() + 2;

    public ClearStatus Status
    {
        get
        {
            long frame = CurrentFrame();
            if (frame - Volatile.Read(ref _lastClaimedFrame) <= 2) return ClearStatus.ClearedByThis;
            if (frame - Volatile.Read(ref _lastClearedFrame[0]) <= 2) return ClearStatus.ClearedByOther;
            return ClearStatus.NotCleared;
        }
    }

    private static long CurrentFrame()
    {
        var framework = GameFramework.Instance();
        return framework != null ? framework->FrameCounter : -1;
    }

    private void AtkServerDrawDetour(AtkServer* self, bool a2)
    {
        _drawHook.Original(self, a2);
        try
        {
            long frame = CurrentFrame();
            if (frame < 0 || frame > _requestedUntil) return;
            if (Interlocked.Exchange(ref _lastClearedFrame[0], frame) == frame) return;
            Volatile.Write(ref _lastClaimedFrame, frame);
            Queue();
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Backbuffer alpha clear failed.");
        }
    }

    private void Queue()
    {
        var tls = ThreadLocals.ThreadLocalInstance();
        var ctx = tls != null && tls->IsInitialized ? tls->GraphicsKernelContext : null;
        var cmd = ctx != null ? (RenderCommandCallback*)ctx->AllocateCommand((ulong)sizeof(RenderCommandCallback)) : null;
        if (cmd == null) return;

        ulong seq;
        lock (_gate)
        {
            seq = _nextSeq++;
            DropStale();
            _inFlight[seq] = (nint)cmd;
        }

        cmd->Type = RenderCommandType.Callback;
        cmd->Function = &RenderCallback;
        cmd->Argument = (void*)seq;
        cmd->Flags = 0;

        var savedKey = ctx->SortKey;
        ctx->SortKey = SortKey;
        ctx->PushBackCommand(cmd);
        ctx->SortKey = savedKey;
    }

    private void DropStale()
    {
        List<ulong>? stale = null;
        foreach (var seq in _inFlight.Keys)
        {
            if (seq + MaxFramesInFlight < _nextSeq)
                (stale ??= new()).Add(seq);
        }
        if (stale == null) return;
        foreach (var seq in stale)
            _inFlight.Remove(seq);
    }

    [UnmanagedCallersOnly]
    private static void RenderCallback(void* argument)
    {
        var self = _instance;
        if (self == null) return;
        Interlocked.Increment(ref self._activeCallbacks);
        try
        {
            self.Execute((ulong)argument);
        }
        catch (Exception e)
        {
            PctService.Log.Error(e, "[Pictomancy] Backbuffer alpha clear failed.");
        }
        finally
        {
            Interlocked.Decrement(ref self._activeCallbacks);
        }
    }

    private void Execute(ulong seq)
    {
        lock (_gate)
        {
            if (_disposed || !_inFlight.Remove(seq)) return;
        }

        var immediate = _ctx.Device.ImmediateContext;
        var targets = immediate.OutputMerger.GetRenderTargets(1);
        using var target = targets[0];
        if (target == null) return;

        var viewports = immediate.Rasterizer.GetViewports<RawViewportF>();
        if (viewports.Length == 0) return;

        var c = _ctx.Context;
        c.Rasterizer.SetViewport(viewports[0]);
        c.Rasterizer.State = _rs;
        c.OutputMerger.SetBlendState(_blend);
        c.OutputMerger.SetTargets(target);
        c.InputAssembler.PrimitiveTopology = PrimitiveTopology.TriangleList;
        c.VertexShader.Set(_vs);
        c.PixelShader.Set(_ps);
        c.Draw(3, 0);
        using var cmds = c.FinishCommandList(false);
        immediate.ExecuteCommandList(cmds, true);
    }

    public void Dispose()
    {
        _drawHook.Disable();

        lock (_gate)
        {
            _disposed = true;
            // Queued commands can run after unload.
            foreach (var (seq, cmd) in _inFlight)
            {
                if (seq + MaxFramesInFlight >= _nextSeq)
                    ((RenderCommandCallback*)cmd)->Function = NativeNoOp.Pointer;
            }
            _inFlight.Clear();
        }

        var sw = Stopwatch.StartNew();
        while (Volatile.Read(ref _activeCallbacks) > 0 && sw.ElapsedMilliseconds < 1000)
            Thread.Yield();

        if (_instance == this) _instance = null;
        _drawHook.Dispose();
        _rs.Dispose();
        _blend.Dispose();
        _ps.Dispose();
        _vs.Dispose();
        _ctx.Dispose();
        PctService.PluginInterface.RelinquishData(SharedKey);
    }

    // Queued commands can run after the plugin's code is freed on unload. Dispose repoints them to this stub, which is never freed.
    // Its address is shared so every Pictomancy instance reuses one stub for the game session instead of leaking one per load.
    private static class NativeNoOp
    {
        // Never relinquished; dropping it would make the next load allocate a new stub
        private const string SharedKey = "Pictomancy.NoOpStub.v1";

        private static delegate* unmanaged<void*, void> _pointer;

        public static delegate* unmanaged<void*, void> Pointer
        {
            get
            {
                if (_pointer == null) _pointer = (delegate* unmanaged<void*, void>)GetOrCreate();
                return _pointer;
            }
        }

        private static nint GetOrCreate()
        {
            var shared = PctService.PluginInterface.GetOrCreateData(SharedKey, () => new long[1]);
            long existing = Volatile.Read(ref shared[0]);
            if (existing != 0) return (nint)existing;

            const uint MemCommitReserve = 0x1000 | 0x2000;
            const uint MemRelease = 0x8000;
            const uint PageReadWrite = 0x04;
            const uint PageExecuteRead = 0x20;
            var mem = (byte*)VirtualAlloc(null, 1, MemCommitReserve, PageReadWrite);
            if (mem == null) throw new InvalidOperationException("VirtualAlloc failed");
            mem[0] = 0xC3; // ret
            VirtualProtect(mem, 1, PageExecuteRead, out _);

            existing = Interlocked.CompareExchange(ref shared[0], (long)mem, 0);
            if (existing == 0) return (nint)mem;
            VirtualFree(mem, 0, MemRelease);
            return (nint)existing;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern void* VirtualAlloc(void* address, nuint size, uint allocationType, uint protect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualProtect(void* address, nuint size, uint newProtect, out uint oldProtect);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool VirtualFree(void* address, nuint size, uint freeType);
    }
}
