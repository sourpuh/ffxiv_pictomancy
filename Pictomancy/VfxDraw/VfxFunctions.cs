using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using System.Runtime.InteropServices;

namespace Pictomancy.VfxDraw;

public static unsafe class VfxFunctions
{
    public const string PoolName = "Client.System.Scheduler.Instance.VfxObject";

    // Kept from VFXEditor; CS does not currently expose static VFX teardown.
    public const string StaticVfxRemoveSig = "40 53 48 83 EC 20 48 8B D9 48 8B 89 ?? ?? ?? ?? 48 85 C9 74 28 33 D2 E8 ?? ?? ?? ?? 48 8B 8B ?? ?? ?? ?? 48 85 C9";
    public delegate nint RemoveStaticVfxDelegate(VfxObject* vfx);
    public static RemoveStaticVfxDelegate RemoveStaticVfx = null!;

    public const string ActorVfxCreateSig = "40 53 55 56 57 48 81 EC ?? ?? ?? ?? 0F 29 B4 24 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 0F B6 AC 24 ?? ?? ?? ?? 0F 28 F3 49 8B F8";
    public delegate VfxObject* ActorVfxCreateDelegate(byte* path, nint target, nint source, float a4, byte a5, ushort a6, byte a7);
    public static ActorVfxCreateDelegate ActorVfxCreate = null!;

    public const string ActorVfxRemoveSig = "0F 11 48 10 48 8D 05";
    public delegate nint ActorVfxRemoveDelegate(VfxObject* vfx, byte a2);
    public static ActorVfxRemoveDelegate ActorVfxRemove = null!;

    internal static void Initialize()
    {
        var scanner = PctService.SigScanner;
        RemoveStaticVfx = Marshal.GetDelegateForFunctionPointer<RemoveStaticVfxDelegate>(scanner.ScanText(StaticVfxRemoveSig));
        ActorVfxCreate = Marshal.GetDelegateForFunctionPointer<ActorVfxCreateDelegate>(scanner.ScanText(ActorVfxCreateSig));

        // ActorVfxRemove is referenced via a RIP-relative LEA, not a direct function start.
        var actorVfxRemoveLea = scanner.ScanText(ActorVfxRemoveSig) + 7;
        var actorVfxRemove = actorVfxRemoveLea + Marshal.ReadInt32(actorVfxRemoveLea) + 4;
        ActorVfxRemove = Marshal.GetDelegateForFunctionPointer<ActorVfxRemoveDelegate>(actorVfxRemove);
    }

    internal static byte[] PathBytes(string path) => System.Text.Encoding.UTF8.GetBytes(path + '\0');
}
