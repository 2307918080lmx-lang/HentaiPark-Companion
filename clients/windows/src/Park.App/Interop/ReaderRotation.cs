using System.Runtime.InteropServices;

namespace Park.App.Interop;

/// <summary>Windows 的旋转首选项属于进程。仅由当前活动阅读窗口持有，离开时交还原策略。</summary>
internal sealed class ReaderRotation
{
    private static ReaderRotation? owner;
    private uint previous;
    private uint applied;

    [DllImport("user32.dll")] private static extern bool GetAutoRotationState(out uint state);
    [DllImport("user32.dll")] private static extern bool GetDisplayAutoRotationPreferences(out uint preferences);
    [DllImport("user32.dll")] private static extern bool SetDisplayAutoRotationPreferences(uint preferences);

    internal static bool Available => GetAutoRotationState(out uint state) && state == 0;

    internal bool Update(bool active, string preference)
    {
        uint mask = preference switch { "portrait" => 2u | 8u, "landscape" => 1u | 4u, _ => 0 };
        if (!active || mask == 0 || !Available)
        {
            Release();
            return true;
        }
        if (owner != this)
        {
            owner?.Release();
            if (!GetDisplayAutoRotationPreferences(out previous)) return false;
        }
        if (owner == this && applied == mask) return true;
        if (!SetDisplayAutoRotationPreferences(mask)) return false;
        applied = mask;
        owner = this;
        return true;
    }

    internal void Release()
    {
        if (owner != this) return;
        if (GetDisplayAutoRotationPreferences(out var current) && current == applied)
            SetDisplayAutoRotationPreferences(previous);
        owner = null;
    }
}
