using System;
using System.Linq;
using HsMagic.Mirror;
using Newtonsoft.Json.Linq;

namespace HSJeeves.Collection
{
	// CollectionReading -> body of PUT {ApiUrl}/collection (jeeves-api docs/collection-payload.md, schemaVersion 1).
	public static class CollectionPayloadBuilder
	{
		public const int SchemaVersion = 1;

		// accountKey is "hi:lo" (Snapshot.AccountKey). Returns null when it cannot be parsed: never upload without an identity.
		public static JObject? Build(CollectionReading c, string region, string accountKey, string? battleTag, DateTimeOffset capturedAt)
		{
			if(!TryParseAccount(accountKey, out var hi, out var lo))
				return null;
			var p = new JObject
			{
				["schemaVersion"] = SchemaVersion,
				["capturedAt"] = capturedAt.ToString("yyyy-MM-ddTHH:mm:sszzz"),
				["region"] = region,
				["accountId"] = new JObject { ["hi"] = hi, ["lo"] = lo },
				["contentHash"] = c.ContentHash,
				["cards"] = new JArray(c.Cards.Select(x => new JArray(x.CardId, x.Normal, x.Golden, x.Signature, x.Diamond))),
				["boosters"] = new JArray(c.Boosters.Where(b => b.Count > 0).Select(b => new JObject { ["id"] = b.Id, ["count"] = b.Count })),
			};
			if(!string.IsNullOrWhiteSpace(battleTag))
				p["battleTag"] = battleTag;
			return p;
		}

		public static bool TryParseAccount(string key, out ulong hi, out ulong lo)
		{
			hi = lo = 0;
			var parts = (key ?? "").Split(':');
			return parts.Length == 2 && ulong.TryParse(parts[0], out hi) && ulong.TryParse(parts[1], out lo) && (hi != 0 || lo != 0);
		}

		// The server's account key, "<hi>-<lo>".
		public static string ServerAccountId(string accountKey) => accountKey.Replace(':', '-');
	}
}
