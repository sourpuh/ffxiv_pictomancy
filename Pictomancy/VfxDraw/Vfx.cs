using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using System.Numerics;
using CSQuaternion = FFXIVClientStructs.FFXIV.Common.Math.Quaternion;

namespace Pictomancy.VfxDraw;

public unsafe class Vfx : IDisposable
{
    internal string? path;
    internal Vector3 position;
    internal Vector3 size;
    internal float rotation;
    internal Vector4 color;
    internal VfxObject* vfx;
    internal bool pctOwned = false;

    public static Vfx Create(string path, Vector3 position, Vector3 size, float rotation, Vector4? color = null)
    {
        var obj = CreateVfxInternal(path, position, size, rotation, color ?? Vector4.One);
        Vfx wrapper = new(path, obj, position, size, rotation, color ?? Vector4.One);
        wrapper.pctOwned = true;
        return wrapper;
    }

    public static Vfx Wrap(VfxObject* data, Vector3 position, Vector3 size, float rotation, Vector4? color = null)
    {
        return new(null, data, position, size, rotation, color ?? Vector4.One);
    }

    private Vfx(string? path, VfxObject* data, Vector3 position, Vector3 size, float rotation, Vector4 color)
    {
        if (data == null) throw new ArgumentNullException(nameof(data), "null vfx data");
        this.path = path;
        this.vfx = data;
        this.position = position;
        this.size = size;
        this.rotation = rotation;
        this.color = color;
    }

    public bool IsValid => vfx != null;

    public void Dispose()
    {
        if (pctOwned && IsValid)
            VfxFunctions.RemoveStaticVfx(vfx);
        vfx = null;
    }

    private static VfxObject* CreateVfxInternal(string path, Vector3 position, Vector3 size, float rotation, Vector4 color)
    {
        var obj = VfxObject.Create(path, VfxFunctions.PoolName);
        if (obj == null)
            throw new InvalidOperationException($"VfxObject.Create returned null for '{path}'");

        ApplyTransform(obj, position, size, rotation);
        obj->Color = color;
        obj->SomeFlags &= 0xF7;
        // -1 flags: keep the VFX alive until we explicitly remove it (per-frame tracking).
        obj->Update(0.0f, -1);
        return obj;
    }

    public void UpdatePosition(Vector3 position)
    {
        UpdateTransform(position, size, rotation);
    }

    public void UpdateScale(Vector3 scale)
    {
        UpdateTransform(position, scale, rotation);
    }

    public void UpdateRotation(float rotation)
    {
        UpdateTransform(position, size, rotation);
    }

    public void UpdateTransform(Vector3 position, Vector3 size, float rotation)
    {
        MaybeRefreshVfxResourceInstance();
        if (!IsValid) return;
        if (this.position == position && this.rotation == rotation && this.size == size) return;

        this.position = position;
        this.size = size;
        this.rotation = rotation;
        ApplyTransform(vfx, position, size, rotation);
    }

    public void UpdateColor(Vector4 color)
    {
        if (!IsValid) return;
        if (this.color == color) return;

        this.color = color;
        vfx->Color = color;
    }

    private void MaybeRefreshVfxResourceInstance()
    {
        if (!IsValid && pctOwned && path != null)
        {
            vfx = CreateVfxInternal(path, position, size, rotation, color);
        }
    }

    private static void ApplyTransform(VfxObject* obj, Vector3 position, Vector3 size, float rotation)
    {
        obj->Position = position;
        obj->Scale = size;
        obj->Rotation = CSQuaternion.CreateFromYawPitchRoll(rotation, 0, 0);
        obj->IsTransformChanged = true;
        obj->UpdateTransforms(true);
    }
}
