# Sets the display scale of every active display at once, as Settings > Display does.
# Usage: set-dpi.ps1 150
param([int]$Percent = 150)
Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class AunDpi {
  [StructLayout(LayoutKind.Sequential)] public struct LUID { public uint Low; public int High; }
  [StructLayout(LayoutKind.Sequential)] public struct Header { public int Type; public int Size; public LUID Adapter; public uint Id; }
  [StructLayout(LayoutKind.Sequential)] public struct GetScale { public Header H; public int Min; public int Cur; public int Max; }
  [StructLayout(LayoutKind.Sequential)] public struct SetScale { public Header H; public int Rel; }
  [StructLayout(LayoutKind.Sequential)] public struct Source { public LUID Adapter; public uint Id; public uint ModeIdx; public uint Flags; }
  [StructLayout(LayoutKind.Sequential, Size = 72)] public struct PathInfo { public Source Src; }
  [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
  [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint flags, ref uint np, [Out] PathInfo[] paths, ref uint nm, [Out] byte[] modes, IntPtr topology);
  [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref GetScale g);
  [DllImport("user32.dll")] public static extern int DisplayConfigSetDeviceInfo(ref SetScale s);
  static readonly int[] Steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
  static GetScale Read(Source s) {
    var g = new GetScale(); g.H.Type = -3; g.H.Size = Marshal.SizeOf(typeof(GetScale)); g.H.Adapter = s.Adapter; g.H.Id = s.Id;
    DisplayConfigGetDeviceInfo(ref g); return g;
  }
  public static string Apply(int percent) {
    uint np, nm; var r = GetDisplayConfigBufferSizes(2, out np, out nm); if (r != 0) return "sizes " + r;
    var paths = new PathInfo[np]; var modes = new byte[nm * 64];
    r = QueryDisplayConfig(2, ref np, paths, ref nm, modes, IntPtr.Zero); if (r != 0) return "query " + r;
    var text = "";
    for (int i = 0; i < np; i++) {
      var g = Read(paths[i].Src);
      int rec = Math.Abs(g.Min), want = Array.IndexOf(Steps, percent) - rec;
      want = Math.Max(g.Min, Math.Min(g.Max, want));
      var s = new SetScale(); s.H.Type = -4; s.H.Size = Marshal.SizeOf(typeof(SetScale)); s.H.Adapter = paths[i].Src.Adapter; s.H.Id = paths[i].Src.Id; s.Rel = want;
      var set = DisplayConfigSetDeviceInfo(ref s);
      var after = Read(paths[i].Src);
      text += "display " + i + ": recommended " + Steps[rec] + "% range " + Steps[rec + g.Min] + ".." + Steps[rec + g.Max] + "% set=" + set + " now " + Steps[rec + after.Cur] + "%\n";
    }
    return text;
  }
}
"@
[AunDpi]::Apply($Percent)
Start-Sleep -Seconds 3
Add-Type -AssemblyName System.Windows.Forms
"screen " + [System.Windows.Forms.Screen]::PrimaryScreen.Bounds + " work " + [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
