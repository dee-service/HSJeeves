using System;
using System.Runtime.InteropServices;

namespace HSJeeves.Overlay
{
	internal static class NativeMethods
	{
		[StructLayout(LayoutKind.Sequential)]
		public struct RECT { public int Left, Top, Right, Bottom; }

		[StructLayout(LayoutKind.Sequential)]
		private struct POINT { public int X, Y; }

		private const int GWL_EXSTYLE = -20;
		private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
		private const uint SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;
		private static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

		[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
		[DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
		[DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hWnd, ref POINT pt);
		[DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
		[DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
		[DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
		[DllImport("user32.dll")]
		private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
		[DllImport("user32.dll", EntryPoint = "GetWindowLong")] private static extern int GetWindowLong32(IntPtr hWnd, int index);
		[DllImport("user32.dll", EntryPoint = "SetWindowLong")] private static extern int SetWindowLong32(IntPtr hWnd, int index, int value);
		[DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int index);
		[DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")] private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int index, IntPtr value);

		// Mouse clicks pass through, never takes focus, not listed in Alt+Tab.
		public static void MakeClickThrough(IntPtr hwnd)
		{
			var extra = WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
			if(IntPtr.Size == 8)
				SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64() | (long)(uint)extra));
			else
				SetWindowLong32(hwnd, GWL_EXSTYLE, GetWindowLong32(hwnd, GWL_EXSTYLE) | extra);
		}

		public static void PlaceTopmost(IntPtr hwnd, int x, int y) =>
			SetWindowPos(hwnd, HWND_TOPMOST, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);

		// Client area of a window in screen pixels.
		public static bool TryGetClientRect(IntPtr hwnd, out RECT screen)
		{
			screen = default;
			if(!GetClientRect(hwnd, out var rc))
				return false;
			var origin = new POINT();
			if(!ClientToScreen(hwnd, ref origin))
				return false;
			screen = new RECT { Left = origin.X, Top = origin.Y, Right = origin.X + rc.Right, Bottom = origin.Y + rc.Bottom };
			return rc.Right > 0 && rc.Bottom > 0;
		}

		public static bool IsForegroundOf(uint pid)
		{
			GetWindowThreadProcessId(GetForegroundWindow(), out var fg);
			return fg == pid;
		}
	}
}
