using System;
using HearthMirror;
using HsMagic.Mirror;

namespace HSJeeves.Collection
{
	// What CollectionSync needs from the game. Faked in tests.
	public interface ICollectionSource
	{
		CollectionFingerprint? Fingerprint();
		bool IsOpeningPack();
		CollectionReading? Read();
	}

	// Live: the shared HearthMirror client (one thread at a time; the tracker tick is that thread).
	public sealed class LiveCollectionSource : ICollectionSource
	{
		public CollectionFingerprint? Fingerprint() => Reflection.Client.GetCollectionFingerprint();
		public bool IsOpeningPack() => Reflection.Client.IsOpeningPack();
		public CollectionReading? Read() => Reflection.Client.GetCollection();
	}
}
