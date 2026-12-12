using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ChildEnum {
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr data);
 public delegate bool EnumProc(IntPtr h, IntPtr data);
 [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr data);
 [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
 public struct RECT { public int Left,Top,Right,Bottom; }
 public static void Dump(IntPtr parent){ EnumChildWindows(parent,(h,d)=>{ var sb=new StringBuilder(128); GetWindowText(h,sb,128); RECT r; GetWindowRect(h,out r); Console.WriteLine("child hwnd="+h.ToInt64()+" rect="+r.Left+","+r.Top+","+r.Right+","+r.Bottom+" title="+sb); return true;},IntPtr.Zero); }
 public static IntPtr Find(string title){ IntPtr res=IntPtr.Zero; EnumWindows((h,d)=>{var sb=new StringBuilder(256);GetWindowText(h,sb,256);if(sb.ToString()==title)res=h;return true;},IntPtr.Zero); return res; }
}
