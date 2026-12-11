using System;
using System.IO;
using HSJeeves.Tracking;
using HSJeeves.Upload;
using HsMagic.Core;
using Newtonsoft.Json;

namespace HSJeeves.Collection
{
	// Glue, called once per tracker tick: feeds the sync tracker (HS-Magic) and, when it says so, reads the
	// collection and uploads it. Opt-in (Settings.SyncCollection).
	//
	// No disk queue: a failed upload is simply asked for again by the tracker (backoff 10s..5min) and the next
	// attempt reads the collection afresh, so a retry never sends an old snapshot.
	public sealed class CollectionSync
	{
		private readonly Settings _settings;
		private readonly ICollectionSource _source;
		private readonly CollectionApi _api;
		private readonly UploadQueue _queue;
		private readonly CollectionSyncTracker _tracker = new CollectionSyncTracker();
		private bool _wasValid;

		// For the tray menu (read from the UI thread).
		public volatile string Status = "";
		public int DryRunWritten { get; private set; }

		public CollectionSync(Settings settings, ICollectionSource source, CollectionApi api, UploadQueue queue)
		{
			_settings = settings;
			_source = source;
			_api = api;
			_queue = queue;
		}

		public void Tick(Snapshot snap, DateTimeOffset now)
		{
			if(!_settings.SyncCollection)
			{
				Status = "";
				_tracker.Reset(); // switching it on later starts with a fresh sync
				_wasValid = false;
				return;
			}
			if(!snap.Valid)
			{
				if(_wasValid) _tracker.Reset(); // Hearthstone closed or restarted: sync again when it is back
				_wasValid = false;
				Status = "Card collection: waiting for Hearthstone";
				return;
			}
			_wasValid = true;

			if(!_settings.DryRun)
			{
				if(string.IsNullOrEmpty(_settings.Key)) { Status = "Card collection: API key missing"; return; }
				if(_queue.KeyRejected) { Status = "Card collection: API key rejected"; return; }
			}

			var obs = new CollectionObservation { NowUtc = now.UtcDateTime, Scene = snap.Scene, AccountId = snap.AccountKey.Length == 0 ? null : snap.AccountKey };
			try { obs.IsOpeningPack = _source.IsOpeningPack(); } catch(Exception) { }
			try { obs.Fingerprint = _source.Fingerprint(); } catch(Exception) { }

			var req = _tracker.Observe(obs);
			if(req == null)
				return;
			Sync(req, snap, now);
		}

		private void Sync(CollectionSyncRequest req, Snapshot snap, DateTimeOffset now)
		{
			try
			{
				var c = _source.Read();
				if(c == null || !c.Ready)
				{
					_tracker.MarkFailed(DateTime.UtcNow);
					Log.Info("collection sync (" + req.Reason + "): collection not loaded yet, will retry");
					return;
				}
				if(!c.Consistent)
					Log.Warn("collection read is not consistent with the server count (read " + c.TotalCopies + " + unknown " + c.UnknownVersionCopies + " vs " + c.ExpectedCopies + ")");

				var payload = CollectionPayloadBuilder.Build(c, snap.Region, req.AccountId, snap.PlayerBattleTag, now);
				if(payload == null)
				{
					// Unreadable account id: not an upload we can attribute. Try again after the backoff.
					_tracker.MarkFailed(DateTime.UtcNow);
					Log.Warn("collection sync skipped: account id '" + req.AccountId + "' is not usable");
					return;
				}

				if(_settings.DryRun)
				{
					Directory.CreateDirectory(AppPaths.DryRun);
					File.WriteAllText(Path.Combine(AppPaths.DryRun, "collection-" + CollectionPayloadBuilder.ServerAccountId(req.AccountId) + ".json"),
						payload.ToString(Formatting.Indented));
					DryRunWritten++;
					_tracker.MarkSynced(c.Fingerprint, DateTime.UtcNow);
					Status = "Card collection: dry run, nothing sent (" + c.UniqueCards + " cards)";
					Log.Info("dry run: collection payload written (" + c.UniqueCards + " cards, " + c.TotalCopies + " copies)");
					return;
				}

				var outcome = _api.Put(payload);
				switch(outcome)
				{
					case CollectionOutcome.Stored:
					case CollectionOutcome.Unchanged:
					case CollectionOutcome.Stale: // the server holds a newer snapshot: nothing to resend
						_tracker.MarkSynced(c.Fingerprint, DateTime.UtcNow);
						Status = "Card collection: synced " + now.ToString("HH:mm") + " (" + c.UniqueCards + " cards)";
						Log.Info("collection sync (" + req.Reason + "): " + outcome + ", " + c.UniqueCards + " cards, " + c.TotalCopies + " copies, read " + c.ReadMilliseconds + " ms");
						break;
					case CollectionOutcome.Unauthorized:
						_queue.MarkKeyRejected();
						_tracker.MarkFailed(DateTime.UtcNow);
						Log.Warn("server rejected the API key (401) on the collection upload. Uploads paused.");
						break;
					case CollectionOutcome.Rejected:
						// The server will not accept this body; hammering would not help. Wait for the next change.
						_tracker.MarkSynced(c.Fingerprint, DateTime.UtcNow);
						Status = "Card collection: server rejected the upload";
						Log.Warn("server rejected the collection upload (400/413)");
						break;
					default:
						_tracker.MarkFailed(DateTime.UtcNow);
						Status = "Card collection: upload failed, will retry";
						Log.Info("collection sync (" + req.Reason + ") failed, will retry");
						break;
				}
			}
			catch(Exception ex)
			{
				_tracker.MarkFailed(DateTime.UtcNow);
				Log.Warn("collection sync failed: " + ex.Message);
			}
		}
	}
}
