using HSJeeves.Upload;

namespace HSJeeves.Overlay
{
	public static class OverlayText
	{
		public static string For(OverlayStatus s)
		{
			switch(s)
			{
				case OverlayStatus.Online: return "HSJeeves - online";
				case OverlayStatus.ServerUnreachable: return "HSJeeves - server unreachable";
				case OverlayStatus.TokenIssue: return "HSJeeves - token issue";
				default: return "HSJeeves - checking...";
			}
		}
	}
}
