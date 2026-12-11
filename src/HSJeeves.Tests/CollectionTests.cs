using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HSJeeves.Collection;
using HSJeeves.Tracking;
using HSJeeves.Upload;
using HsMagic.Mirror;
using Newtonsoft.Json.Linq;
using Xunit;

namespace HSJeeves.Tests
{
	[Collection("data-folder")] // these share the HSJEEVES_DATA folder: not in parallel
	public class CollectionTests
	{
		static CollectionTests()
		{
			Environment.SetEnvironmentVariable("HSJEEVES_DATA", Path.Combine(Path.GetTempPath(), "hsjeeves-coll-tests-" + Guid.NewGuid()));
		}

		private const string Account = "144115198130930503:52368826";

		private sealed class FakeHandler : HttpMessageHandler
		{
			public int Status = 200;
			public string Body = "{\"status\":\"ok\",\"result\":\"stored\"}";
			public bool Throw;
			public int Calls;
			public HttpMethod? Method;
			public string? Url, Auth, Encoding;
			public JObject? Sent;
			protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
			{
				Calls++;
				Method = request.Method;
				Url = request.RequestUri!.ToString();
				Auth = request.Headers.Authorization?.ToString();
				Encoding = string.Join(",", request.Content!.Headers.ContentEncoding);
				using(var gz = new GZipStream(request.Content.ReadAsStreamAsync().GetAwaiter().GetResult(), CompressionMode.Decompress))
				using(var r = new StreamReader(gz))
					Sent = JObject.Parse(r.ReadToEnd());
				if(Throw) throw new HttpRequestException("down");
				return Task.FromResult(new HttpResponseMessage((HttpStatusCode)Status) { Content = new StringContent(Body) });
			}
		}

		private sealed class FakeSource : ICollectionSource
		{
			public CollectionFingerprint? Fp = new CollectionFingerprint { Ready = true, CollectionSize = 5 };
			public bool Opening = false;
			public int Reads;
			public CollectionReading? Reading = Reading5();
			public CollectionFingerprint? Fingerprint() => Fp;
			public bool IsOpeningPack() => Opening;
			public CollectionReading? Read() { Reads++; return Reading; }
		}

		private static CollectionReading Reading5() => new CollectionReading
		{
			Ready = true,
			Cards = new List<CardCount> { new CardCount { CardId = "A", Normal = 2 }, new CardCount { CardId = "B", Golden = 3 } },
			UniqueCards = 2, TotalCopies = 5, ExpectedCopies = 5, ContentHash = "abc",
			Boosters = new List<BoosterCount> { new BoosterCount { Id = 1, Count = 3 }, new BoosterCount { Id = 9, Count = 0 } },
			Fingerprint = new CollectionFingerprint { Ready = true, CollectionSize = 5 },
		};

		private static Snapshot Snap(bool valid = true, int scene = 3) => new Snapshot
		{
			Valid = valid, Scene = scene, Region = "EU", AccountKey = Account, PlayerBattleTag = "Deesnow#2794",
		};

		private static (CollectionSync sync, FakeHandler h, FakeSource src, Settings s) Make(bool dryRun = false, bool enabled = true)
		{
			var s = new Settings { Key = "k", DryRun = dryRun, SyncCollection = enabled, ApiUrl = "https://x.test/API/" };
			var h = new FakeHandler();
			var src = new FakeSource();
			var api = new CollectionApi(s, new HttpClient(h));
			return (new CollectionSync(s, src, api, new UploadQueue(s, new HttpClient(h))), h, src, s);
		}

		private static void Reset()
		{
			if(Directory.Exists(AppPaths.DryRun)) Directory.Delete(AppPaths.DryRun, true);
		}

		[Fact]
		public void Payload_MatchesContract()
		{
			var p = CollectionPayloadBuilder.Build(Reading5(), "EU", Account, "Deesnow#2794", new DateTimeOffset(2026, 12, 11, 15, 20, 0, TimeSpan.FromHours(1)))!;
			Assert.Equal(1, (int)p["schemaVersion"]!);
			Assert.Equal("2026-12-11T15:20:00+01:00", (string)p["capturedAt"]!);
			Assert.Equal("EU", (string)p["region"]!);
			Assert.Equal(144115198130930503UL, (ulong)p["accountId"]!["hi"]!);
			Assert.Equal(52368826UL, (ulong)p["accountId"]!["lo"]!);
			Assert.Equal("Deesnow#2794", (string)p["battleTag"]!);
			Assert.Equal("abc", (string)p["contentHash"]!);
			Assert.Equal(new JArray("A", 2, 0, 0, 0), p["cards"]![0]);
			Assert.Equal(new JArray("B", 0, 3, 0, 0), p["cards"]![1]);
			Assert.Single((JArray)p["boosters"]!); // the zero-count stack is not sent
			Assert.Equal(1, (int)p["boosters"]![0]!["id"]!);
		}

		[Theory]
		[InlineData("")]
		[InlineData("abc")]
		[InlineData("0:0")]
		[InlineData("1:x")]
		[InlineData("1:2:3")]
		public void Payload_NeedsAUsableAccount(string key)
		{
			Assert.Null(CollectionPayloadBuilder.Build(Reading5(), "EU", key, null, DateTimeOffset.Now));
		}

		[Fact]
		public void Payload_WithoutBattleTag_OmitsTheField()
		{
			var p = CollectionPayloadBuilder.Build(Reading5(), "EU", Account, " ", DateTimeOffset.Now)!;
			Assert.Null(p["battleTag"]);
		}

		[Theory]
		[InlineData(200, "{\"result\":\"stored\"}", CollectionOutcome.Stored)]
		[InlineData(200, "{\"result\":\"unchanged\"}", CollectionOutcome.Unchanged)]
		[InlineData(200, "{\"result\":\"stale\"}", CollectionOutcome.Stale)]
		[InlineData(200, "not json", CollectionOutcome.Stored)]
		[InlineData(401, "", CollectionOutcome.Unauthorized)]
		[InlineData(400, "", CollectionOutcome.Rejected)]
		[InlineData(413, "", CollectionOutcome.Rejected)]
		[InlineData(429, "", CollectionOutcome.Retry)]
		[InlineData(500, "", CollectionOutcome.Retry)]
		[InlineData(0, "", CollectionOutcome.Retry)]
		public void Classify(int status, string body, CollectionOutcome expected) =>
			Assert.Equal(expected, CollectionApi.Classify(status, body));

		[Fact]
		public void Api_SendsGzippedPutToTheCollectionRoute()
		{
			var s = new Settings { Key = "secret", ApiUrl = "https://x.test/API/" };
			var h = new FakeHandler();
			var r = new CollectionApi(s, new HttpClient(h)).Put(new JObject { ["a"] = 1 });
			Assert.Equal(CollectionOutcome.Stored, r);
			Assert.Equal(HttpMethod.Put, h.Method);
			Assert.Equal("https://x.test/API/collection", h.Url);
			Assert.Equal("Bearer secret", h.Auth);
			Assert.Equal("gzip", h.Encoding);
			Assert.Equal(1, (int)h.Sent!["a"]!);
		}

		[Fact]
		public void Api_NetworkError_IsRetry()
		{
			var s = new Settings { Key = "k" };
			Assert.Equal(CollectionOutcome.Retry, new CollectionApi(s, new HttpClient(new FakeHandler { Throw = true })).Put(new JObject()));
		}

		[Fact]
		public void Off_ByDefault_DoesNothing()
		{
			Assert.False(new Settings().SyncCollection);
			var (sync, h, src, _) = Make(enabled: false);
			for(var i = 0; i < 10; i++)
				sync.Tick(Snap(), DateTimeOffset.Now.AddSeconds(i * 5));
			Assert.Equal(0, h.Calls);
			Assert.Equal(0, src.Reads);
		}

		// Ticks one second apart from t0; returns the first tick that uploaded.
		private static int RunUntilUpload(CollectionSync sync, FakeHandler h, Snapshot snap, DateTimeOffset t0, int from = 0, int seconds = 30)
		{
			for(var i = from; i < from + seconds; i++)
			{
				var before = h.Calls;
				sync.Tick(snap, t0.AddSeconds(i));
				if(h.Calls > before) return i;
			}
			return -1;
		}

		[Fact]
		public void FirstReadyTick_UploadsOnce_AfterTheSettleTime()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			Assert.True(at >= 0, "no upload");
			Assert.Equal(1, h.Calls);
			Assert.Equal("EU", (string)h.Sent!["region"]!);
			Assert.Equal(2, ((JArray)h.Sent["cards"]!).Count);
			Assert.Contains("synced", sync.Status);
			// Nothing changes: no second upload for a long while.
			Assert.Equal(-1, RunUntilUpload(sync, h, Snap(), t0, at + 1, 600));
			Assert.Equal(1, h.Calls);
		}

		[Fact]
		public void ChangedFingerprint_UploadsAgain()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			src.Fp = new CollectionFingerprint { Ready = true, CollectionSize = 10 };
			src.Reading = Reading5();
			src.Reading.Fingerprint = src.Fp;
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, at + 1, 200) > 0);
			Assert.Equal(2, h.Calls);
		}

		[Fact]
		public void NeverReadsDuringAGame()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			Assert.Equal(-1, RunUntilUpload(sync, h, Snap(scene: 4), t0, 0, 300));
			Assert.Equal(0, src.Reads);
		}

		[Fact]
		public void FailedUpload_IsRetriedWithAFreshRead()
		{
			var (sync, h, src, _) = Make();
			h.Status = 503;
			var t0 = DateTimeOffset.Now;
			var first = RunUntilUpload(sync, h, Snap(), t0);
			Assert.True(first >= 0);
			Assert.Contains("retry", sync.Status);
			h.Status = 200;
			var second = RunUntilUpload(sync, h, Snap(), t0, first + 1, 120);
			Assert.True(second > first, "no retry");
			Assert.Equal(2, src.Reads); // read again, not a stored old snapshot
			Assert.Contains("synced", sync.Status);
		}

		[Fact]
		public void Unauthorized_PausesUploads()
		{
			var (sync, h, src, s) = Make();
			h.Status = 401;
			var t0 = DateTimeOffset.Now;
			var first = RunUntilUpload(sync, h, Snap(), t0);
			Assert.True(first >= 0);
			var calls = h.Calls;
			RunUntilUpload(sync, h, Snap(), t0, first + 1, 600);
			Assert.Equal(calls, h.Calls);
			Assert.Contains("rejected", sync.Status);
		}

		[Fact]
		public void Rejected400_IsNotHammered()
		{
			var (sync, h, _, _) = Make();
			h.Status = 400;
			var t0 = DateTimeOffset.Now;
			var first = RunUntilUpload(sync, h, Snap(), t0);
			Assert.True(first >= 0);
			Assert.Equal(-1, RunUntilUpload(sync, h, Snap(), t0, first + 1, 600));
			Assert.Equal(1, h.Calls);
		}

		[Fact]
		public void CollectionNotLoaded_IsNotUploaded_AndIsRetried()
		{
			var (sync, h, src, _) = Make();
			src.Reading = new CollectionReading { Ready = false };
			var t0 = DateTimeOffset.Now;
			Assert.Equal(-1, RunUntilUpload(sync, h, Snap(), t0, 0, 60));
			Assert.True(src.Reads >= 1);
			src.Reading = Reading5();
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, 60, 120) > 0);
		}

		[Fact]
		public void HearthstoneRestart_SyncsAgain()
		{
			var (sync, h, _, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			sync.Tick(Snap(valid: false), t0.AddSeconds(at + 1));
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, at + 2, 200) > 0);
			Assert.Equal(2, h.Calls);
		}

		[Fact]
		public void MissingKey_SendsNothing_UntilOneIsSet()
		{
			var (sync, h, src, s) = Make();
			s.Key = "";
			var t0 = DateTimeOffset.Now;
			Assert.Equal(-1, RunUntilUpload(sync, h, Snap(), t0, 0, 30));
			Assert.Equal(0, src.Reads);
			s.Key = "k";
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, 30, 30) > 0);
		}

		[Fact]
		public void DryRun_WritesAFile_AndSendsNothing()
		{
			Reset();
			var (sync, h, _, _) = Make(dryRun: true);
			var t0 = DateTimeOffset.Now;
			for(var i = 0; i < 20; i++) sync.Tick(Snap(), t0.AddSeconds(i));
			Assert.Equal(0, h.Calls);
			Assert.Equal(1, sync.DryRunWritten);
			var file = Path.Combine(AppPaths.DryRun, "collection-144115198130930503-52368826.json");
			Assert.True(File.Exists(file));
			Assert.Equal("Deesnow#2794", (string)JObject.Parse(File.ReadAllText(file))["battleTag"]!);
		}

		private static CollectionReading Reading(int copies, int size)
		{
			var r = Reading5();
			r.TotalCopies = copies; r.ExpectedCopies = copies;
			r.Fingerprint = new CollectionFingerprint { Ready = true, CollectionSize = size };
			return r;
		}

		[Fact]
		public void NewCards_ShowTheOverlayNoticeFor5Seconds_ButNotTheFirstSync()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			Assert.Null(sync.CurrentNotice(DateTime.UtcNow)); // startup sync: nothing new to announce

			src.Fp = new CollectionFingerprint { Ready = true, CollectionSize = 10 };
			src.Reading = Reading(10, 10);
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, at + 1, 200) > 0);
			Assert.Equal("Your collection is updated", sync.CurrentNotice(DateTime.UtcNow));
			Assert.Equal("Your collection is updated", sync.CurrentNotice(DateTime.UtcNow.AddSeconds(4)));
			Assert.Null(sync.CurrentNotice(DateTime.UtcNow.AddSeconds(6)));
		}

		[Fact]
		public void NoNewCards_NoNotice()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			// Only the unopened packs changed (same copies), and the server stored it.
			src.Fp = new CollectionFingerprint { Ready = true, CollectionSize = 5, UnopenedPacks = 5 };
			src.Reading = Reading(5, 5);
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, at + 1, 200) > 0);
			Assert.Null(sync.CurrentNotice(DateTime.UtcNow));
		}

		[Fact]
		public void ServerUnchanged_NoNotice()
		{
			var (sync, h, src, _) = Make();
			var t0 = DateTimeOffset.Now;
			var at = RunUntilUpload(sync, h, Snap(), t0);
			h.Body = "{\"result\":\"unchanged\"}";
			src.Fp = new CollectionFingerprint { Ready = true, CollectionSize = 10 };
			src.Reading = Reading(10, 10);
			Assert.True(RunUntilUpload(sync, h, Snap(), t0, at + 1, 200) > 0);
			Assert.Null(sync.CurrentNotice(DateTime.UtcNow));
		}
	}
}
