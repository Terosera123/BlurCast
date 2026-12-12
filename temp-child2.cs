using System;
using System.Runtime.InteropServices;
using System.Text;
public static class ChildEnum2 {
 [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr data);
 public delegate bool EnumProc(IntPtr h, IntPtr data);
 [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr data);
 [DllImport("user32.dll")] public static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
 [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
 [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
 [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref POINT p);
 public struct RECT { public int Left,Top,Right,Bottom; }
 public struct POINT { public int X,Y; }
 public static void Dump(IntPtr parent){ RECT pr; GetWindowRect(parent,out pr); Console.WriteLine("parent rect="+pr.Left+","+pr.Top+","+pr.Right+","+pr.Bottom); EnumChildWindows(parent,(h,d)=>{ var sb=new StringBuilder(128); GetWindowText(h,sb,128); RECT r; GetWindowRect(h,out r); Console.WriteLine("child rect="+r.Left+","+r.Top+","+r.Right+","+r.Bottom+" title="+sb); return true;},IntPtr.Zero); }
 public static IntPtr Find(string title){ IntPtr res=IntPtr.Zero; EnumWindows((h,d)=>{var sb=new StringBuilder(256);GetWindowText(h,sb,256);if(sb.ToString()==title)res=h;return true;},IntPtr.Zero); return res; }
}
