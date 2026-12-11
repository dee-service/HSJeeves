using System;
using System.Diagnostics;
using HSJeeves.Upload;

namespace HSJeeves.Overlay
{
	// Runs on the UI thread. Shows the overlay only while: the option is on, Hearthstone runs,
	// is not minimised and is the foreground window. Follows the Hearthstone window.
	internal sealed class OverlayController : IDisposable
	{
		private readonly Settings _settings;
		private readonly Func<OverlayStatus> _status;
		private readonly Func<string?> _notice;
		private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 500 };
		private OverlayWindow? _window;
		private bool _shown;

		public OverlayController(Settings settings, Func<OverlayStatus> status, Func<string?>? notice = null)
		{
			_settings = settings;
			_status = status;
			_notice = notice ?? (() => null);
			_timer.Tick += (s, e) => Tick();
			_timer.Start();
		}

		private void Tick()
		{
			try
			{
				if(!_settings.ShowOverlay || !TryFindHearthstone(out var hwnd, out var pid)
					|| NativeMethods.IsIconic(hwnd) || !NativeMethods.IsForegroundOf(pid)
					|| !NativeMethods.TryGetClientRect(hwnd, out var client))
				{
					Hide();
					return;
				}
				if(_window == null)
					_window = new OverlayWindow();
				var notice = _notice();
				if(notice != null) _window.SetNotice(notice);
				else _window.SetStatus(_status());
				if(!_shown)
				{
					_window.Show();
					_shown = true;
				}
				_window.PlaceBottomCenter(client);
			}
			catch(Exception ex)
			{
				Log.Warn("overlay failed: " + ex.Message);
				Hide();
			}
		}

		private void Hide()
		{
			if(_shown)
			{
				_window?.Hide();
				_shown = false;
			}
		}

		private static bool TryFindHearthstone(out IntPtr hwnd, out uint pid)
		{
			hwnd = IntPtr.Zero;
			pid = 0;
			foreach(var p in Process.GetProcessesByName("Hearthstone"))
			{
				using(p)
				{
					p.Refresh();
					if(hwnd == IntPtr.Zero && p.MainWindowHandle != IntPtr.Zero)
					{
						hwnd = p.MainWindowHandle;
						pid = (uint)p.Id;
					}
				}
			}
			return hwnd != IntPtr.Zero;
		}

		public void Dispose()
		{
			_timer.Stop();
			_timer.Dispose();
			_window?.Close();
			_window = null;
		}
	}
}
