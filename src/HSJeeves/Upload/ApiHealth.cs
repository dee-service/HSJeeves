using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace HSJeeves.Upload
{
	public enum OverlayStatus { Checking, Online, ServerUnreachable, TokenIssue }

	// Background check "is the API reachable and is the key accepted", for the overlay.
	// Uses the same GET {ApiUrl}/check as the Test connection button.
	public sealed class ApiHealth : IDisposable
	{
		private static readonly TimeSpan OkInterval = TimeSpan.FromMinutes(2);
		private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(20);

		private readonly Settings _settings;
		private readonly UploadQueue _queue;
		private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
		private readonly Timer _timer;
		private volatile OverlayStatus _status = OverlayStatus.Checking;
		private int _busy;

		public ApiHealth(Settings settings, UploadQueue queue)
		{
			_settings = settings;
			_queue = queue;
			_timer = new Timer(_ => _ = CheckAsync(), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
		}

		// A key the upload queue saw rejected wins over the last periodic check.
		public OverlayStatus Status => _queue.KeyRejected ? OverlayStatus.TokenIssue : _status;

		// "Unsupported" (server has no /check yet) is not a problem we can see: uploads may still work.
		public static OverlayStatus FromCheck(KeyCheck kind)
		{
			switch(kind)
			{
				case KeyCheck.Valid:
				case KeyCheck.Unsupported: return OverlayStatus.Online;
				case KeyCheck.Rejected: return OverlayStatus.TokenIssue;
				default: return OverlayStatus.ServerUnreachable;
			}
		}

		// After settings changed (new URL or key): do not wait for the next interval.
		public void CheckNow()
		{
			try { _timer.Change(TimeSpan.Zero, Timeout.InfiniteTimeSpan); } catch(ObjectDisposedException) { }
		}

		private async Task CheckAsync()
		{
			if(Interlocked.Exchange(ref _busy, 1) == 1)
				return;
			var next = RetryInterval;
			try
			{
				var r = await ApiClient.CheckKeyAsync(_http, _settings.ApiUrl, _settings.Key).ConfigureAwait(false);
				var status = FromCheck(r.Kind);
				if(status != _status)
					Log.Info("overlay status: " + status + " (" + r.Message + ")");
				_status = status;
				if(status == OverlayStatus.Online)
					next = OkInterval;
			}
			catch(Exception ex)
			{
				Log.Warn("api health check failed: " + ex.Message);
				_status = OverlayStatus.ServerUnreachable;
			}
			finally
			{
				Interlocked.Exchange(ref _busy, 0);
				try { _timer.Change(next, Timeout.InfiniteTimeSpan); } catch(ObjectDisposedException) { }
			}
		}

		public void Dispose()
		{
			_timer.Dispose();
			_http.Dispose();
		}
	}
}
