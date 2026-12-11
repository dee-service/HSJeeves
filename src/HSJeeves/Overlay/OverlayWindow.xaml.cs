using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using HSJeeves.Upload;

namespace HSJeeves.Overlay
{
	// Borderless, transparent, topmost, click-through pill: "HSJeeves - <status>".
	// Rendering only; OverlayController decides when and where it is shown.
	public partial class OverlayWindow : Window
	{
		private static readonly SolidColorBrush Green = Frozen(0x2E, 0xCC, 0x71);
		private static readonly SolidColorBrush Amber = Frozen(0xF5, 0xA6, 0x23);
		private static readonly SolidColorBrush Red = Frozen(0xE7, 0x4C, 0x3C);
		private static readonly SolidColorBrush Grey = Frozen(0x9A, 0xA0, 0xA6);

		public OverlayWindow()
		{
			InitializeComponent();
			SourceInitialized += (s, e) => NativeMethods.MakeClickThrough(Handle);
			SetStatus(OverlayStatus.Checking);
		}

		private IntPtr Handle => new WindowInteropHelper(this).Handle;

		public void SetStatus(OverlayStatus s)
		{
			Label.Text = OverlayText.For(s);
			Dot.Fill = s == OverlayStatus.Online ? Green
				: s == OverlayStatus.ServerUnreachable ? Amber
				: s == OverlayStatus.TokenIssue ? Red : Grey;
		}

		// A short message in place of the status (green dot), for example after a collection upload.
		public void SetNotice(string text)
		{
			Label.Text = text;
			Dot.Fill = Green;
		}

		// Bottom centre of the given client area (screen pixels), a few pixels above its bottom edge.
		internal void PlaceBottomCenter(NativeMethods.RECT client)
		{
			var h = Handle;
			if(h == IntPtr.Zero || !NativeMethods.GetWindowRect(h, out var own))
				return;
			var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
			var w = own.Right - own.Left;
			var x = client.Left + ((client.Right - client.Left) - w) / 2;
			var y = client.Bottom - (own.Bottom - own.Top) - (int)Math.Round(6 * scale);
			NativeMethods.PlaceTopmost(h, x, y);
		}

		private static SolidColorBrush Frozen(byte r, byte g, byte b)
		{
			var br = new SolidColorBrush(Color.FromRgb(r, g, b));
			br.Freeze();
			return br;
		}
	}
}
