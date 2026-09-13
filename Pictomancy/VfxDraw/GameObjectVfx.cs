using Dalamud.Game.ClientState.Objects.Types;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using System.Numerics;

namespace Pictomancy.VfxDraw;

public unsafe class GameObjectVfx : IDisposable
{
    internal IGameObject target;
    internal IGameObject source;
    internal Vector3 scale;
    internal Vector4 color;
    internal VfxObject* vfx;

    public static GameObjectVfx Create(string path, IGameObject target, IGameObject source, Vector3 scale, Vector4 color)
    {
        return new(path, target, source, scale, color);
    }

    private GameObjectVfx(string path, IGameObject target, IGameObject source, Vector3 scale, Vector4 color)
    {
        this.target = target;
        this.source = source;
        this.scale = scale;
        this.color = color;
        vfx = CreateGameObjectVfxInternal(path, target, source, scale, color);
        if (vfx == null) throw new ArgumentNullException(nameof(path), "null vfx data");
    }

    public void Dispose()
    {
        if (vfx != null)
            VfxFunctions.ActorVfxRemove(vfx, 1);
        vfx = null;
    }

    private static VfxObject* CreateGameObjectVfxInternal(string path, IGameObject target, IGameObject source, Vector3 scale, Vector4 color)
    {
        var pathBytes = VfxFunctions.PathBytes(path);
        fixed (byte* pathPtr = pathBytes)
        {
            var obj = VfxFunctions.ActorVfxCreate(pathPtr, target.Address, source.Address, -1, 0, 0, 0);
            if (obj == null) return null;
            obj->Scale = scale;
            obj->Color = color;
            return obj;
        }
    }

    public void UpdateColor(Vector4 color)
    {
        if (vfx == null) return;
        if (this.color == color)
            return;

        this.color = color;
        vfx->Color = color;
    }
}
