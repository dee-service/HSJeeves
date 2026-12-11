using System;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace HSJeeves.Collection
{
	public enum CollectionOutcome { Stored, Unchanged, Stale, Retry, Rejected, Unauthorized }

	// PUT {ApiUrl}/collection with the same bearer key as game uploads. Blocking, like UploadQueue.
	public sealed class CollectionApi
	{
		private readonly Settings _settings;
		private readonly HttpClient _http;

		public CollectionApi(Settings settings, HttpClient? http = null)
		{
			_settings = settings;
			_http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
		}

		public static string UrlFor(string apiUrl) => apiUrl.TrimEnd('/') + "/collection";

		public CollectionOutcome Put(JObject payload)
		{
			int status;
			string body = "";
			try
			{
				var req = new HttpRequestMessage(HttpMethod.Put, UrlFor(_settings.ApiUrl)) { Content = GzipJson(payload) };
				req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Key);
				using(var resp = _http.SendAsync(req).GetAwaiter().GetResult())
				{
					status = (int)resp.StatusCode;
					if(status == 200)
						body = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
				}
			}
			catch(Exception ex) when(ex is HttpRequestException || ex is TaskCanceledException)
			{
				Log.Warn("collection upload failed (network): " + ex.Message);
				return CollectionOutcome.Retry;
			}
			return Classify(status, body);
		}

		// 200 by the server's "result"; 401 stop; 400/413 the server will never accept this body (drop it);
		// 429, 408, 5xx and anything else: retry later with a fresh read.
		public static CollectionOutcome Classify(int status, string body)
		{
			if(status == 200)
			{
				string? result = null;
				try { result = (string?)JObject.Parse(body)["result"]; } catch(JsonException) { }
				return result == "unchanged" ? CollectionOutcome.Unchanged
					: result == "stale" ? CollectionOutcome.Stale
					: CollectionOutcome.Stored;
			}
			if(status == 401) return CollectionOutcome.Unauthorized;
			if(status == 400 || status == 413) return CollectionOutcome.Rejected;
			return CollectionOutcome.Retry;
		}

		private static ByteArrayContent GzipJson(JObject payload)
		{
			var raw = Encoding.UTF8.GetBytes(payload.ToString(Formatting.None));
			using(var ms = new MemoryStream())
			{
				using(var gz = new GZipStream(ms, CompressionMode.Compress, true))
					gz.Write(raw, 0, raw.Length);
				var content = new ByteArrayContent(ms.ToArray());
				content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
				content.Headers.ContentEncoding.Add("gzip");
				return content;
			}
		}
	}
}
