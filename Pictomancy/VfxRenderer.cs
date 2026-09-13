using Dalamud.Game.ClientState.Objects.Types;
using Pictomancy.VfxDraw;
using System.Numerics;

namespace Pictomancy;
public class VfxRenderer : IDisposable
{
    static readonly Vector4 White = Vector4.One;

    public static string OmenPath(string name)
    {
        return $"vfx/omen/eff/{name}.avfx";
    }

    public static string LockonPath(string name)
    {
        return $"vfx/lockon/eff/{name}.avfx";
    }

    public static string ChannelingPath(string name)
    {
        return $"vfx/channeling/eff/{name}.avfx";
    }

    public static string CommonPath(string name)
    {
        return $"vfx/common/eff/{name}.avfx";
    }

    InterframeResourceTracker<Vfx> trackedVfx;
    InterframeResourceTracker<GameObjectVfx> trackedGOVfx;

    public VfxRenderer()
    {
        trackedVfx = new();
        trackedGOVfx = new();
    }

    /// <summary>
    /// Add an omen VFX at a position with scale, rotation, and color.
    /// If the ID is specified in consecutive frames, the VFX is updated to match the new parameters.
    /// If the ID is not specified in consecutive frames, the VFX is destroyed.
    /// </summary>
    /// <param name="id">Unique ID used to track the VFX across frames</param>
    /// <param name="name">Name of the omen VFX (not the full path) "vfx/omen/eff/{name}.avfx"</param>
    /// <param name="origin">World position of the origin of the VFX</param>
    /// <param name="scale">Scale</param>
    /// <param name="rotation">Rotation</param>
    /// <param name="color">Color of the VFX; values beyond 1 are supported</param>
    public void AddOmen(string id, string name, Vector3 origin, Vector3? scale = null, float rotation = 0, Vector4? color = null)
    {
        CreateOrUpdateVfx(id, OmenPath(name), origin, scale ?? Vector3.One, rotation, color ?? White);
    }

    /// <summary>
    /// Add a lockon VFX to a target GameObject with scale and color.
    /// If the ID is specified in consecutive frames, the VFX is updated to match the new parameters.
    /// If the ID is not specified in consecutive frames, the VFX is destroyed.
    /// </summary>
    /// <param name="id">Unique ID used to track the VFX across frames</param>
    /// <param name="name">Name of the lockon VFX (not the full path) "vfx/lockon/eff/{name}.avfx"</param>
    /// <param name="target">Target GameObject to be the parent of the VFX</param>
    /// <param name="scale">Scale; not recommended</param>
    /// <param name="color">Color of the VFX; not recommended; values beyond 1 are supported</param>
    public void AddLockon(string id, string name, IGameObject target, Vector3? scale = null, Vector4? color = null)
    {
        CreateOrUpdateVfx(id, LockonPath(name), target, target, scale ?? Vector3.One, color ?? White);
    }

    /// <summary>
    /// Add a channeling VFX between a source and a target GameObjects with scale and color.
    /// If the ID is specified in consecutive frames, the VFX is updated to match the new parameters.
    /// If the ID is not specified in consecutive frames, the VFX is destroyed.
    /// </summary>
    /// <param name="id">Unique ID used to track the VFX across frames</param>
    /// <param name="name">Name of the channeling VFX (not the full path) "vfx/channeling/eff/{name}.avfx"</param>
    /// <param name="target">Target GameObject to be the end point of the VFX</param>
    /// <param name="source">Source GameObject to be the start point of the VFX</param>
    /// <param name="scale">Scale; not recommended</param>
    /// <param name="color">Color of the VFX; not recommended; values beyond 1 are supported</param>
    public void AddChanneling(string id, string name, IGameObject target, IGameObject source, Vector3? scale = null, Vector4? color = null)
    {
        CreateOrUpdateVfx(id, ChannelingPath(name), target, source, scale ?? Vector3.One, color ?? White);
    }

    /// <summary>
    /// Add a common VFX to a target GameObject with scale and color.
    /// If the ID is specified in consecutive frames, the VFX is updated to match the new parameters.
    /// If the ID is not specified in consecutive frames, the VFX is destroyed.
    /// </summary>
    /// <param name="id">Unique ID used to track the VFX across frames</param>
    /// <param name="name">Name of the common VFX (not the full path) "vfx/common/eff/{name}.avfx"</param>
    /// <param name="target">Target GameObject to be the parent of the VFX</param>
    /// <param name="scale">Scale; not recommended</param>
    /// <param name="color">Color of the VFX; not recommended; values beyond 1 are supported</param>
    public void AddCommon(string id, string name, IGameObject target, Vector3? scale = null, Vector4? color = null)
    {
        CreateOrUpdateVfx(id, CommonPath(name), target, target, scale ?? Vector3.One, color ?? White);
    }

    /// <summary>
    /// Add a custom path VFX at a position with scale, rotation, and color.
    /// If the ID is specified in consecutive frames, the VFX is updated to match the new parameters.
    /// If the ID is not specified in consecutive frames, the VFX is destroyed.
    /// </summary>
    /// <param name="id">Unique ID used to track the VFX across frames</param>
    /// <param name="path">Full path of the VFX (such as "vfx/common/eff/fld_mark_a0f.avfx")</param>
    /// <param name="origin">World position of the origin of the VFX</param>
    /// <param name="scale">Scale; this may not be supported by all VFX</param>
    /// <param name="rotation">Rotation; this may not be supported by all VFX</param>
    /// <param name="color">Color of the VFX; values beyond 1 are supported; this may not be supported by all VFX</param>
    public void AddCustom(string id, string path, Vector3 origin, Vector3? scale = null, float rotation = 0, Vector4? color = null)
    {
        CreateOrUpdateVfx(id, path, origin, scale ?? Vector3.One, rotation, color ?? White);
    }

    private void CreateOrUpdateVfx(string id, string path, Vector3 position, Vector3 scale, float rotation, Vector4 color)
    {
        var key = $"{id}##{path}";
        if (trackedVfx.IsTouched(key)) return;

        if (trackedVfx.TryTouchExisting(key, out Vfx vfx))
        {
            vfx.UpdateTransform(position, scale, rotation);
            vfx.UpdateColor(color);
        }
        else
        {
            try
            {
                trackedVfx.TouchNew(key, Vfx.Create(path, position, scale, rotation, color));
            }
            catch (Exception ex)
            {
                PctService.Log.Error(ex, "[Pictomancy] Failed to create VFX '{Path}'", path);
            }
        }
    }

    private void CreateOrUpdateVfx(string id, string path, IGameObject target, IGameObject source, Vector3 scale, Vector4 color)
    {
        var key = $"{id}##{path}";
        if (trackedGOVfx.IsTouched(key)) return;

        if (trackedGOVfx.TryTouchExisting(key, out GameObjectVfx vfx))
        {
            vfx.UpdateColor(color);
        }
        else
        {
            try
            {
                trackedGOVfx.TouchNew(key, GameObjectVfx.Create(path, target, source, scale, color));
            }
            catch (Exception ex)
            {
                PctService.Log.Error(ex, "[Pictomancy] Failed to create GameObject VFX '{Path}'", path);
            }
        }
    }

    internal void Update()
    {
        trackedVfx.Update();
        trackedGOVfx.Update();
    }

    public void Dispose()
    {
        trackedVfx.Dispose();
        trackedGOVfx.Dispose();
    }
}
