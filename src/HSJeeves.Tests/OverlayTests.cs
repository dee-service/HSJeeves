using HSJeeves.Overlay;
using HSJeeves.Upload;
using Xunit;

namespace HSJeeves.Tests
{
	public class OverlayTests
	{
		[Theory]
		[InlineData(KeyCheck.Valid, OverlayStatus.Online)]
		[InlineData(KeyCheck.Unsupported, OverlayStatus.Online)]
		[InlineData(KeyCheck.Rejected, OverlayStatus.TokenIssue)]
		[InlineData(KeyCheck.Unreachable, OverlayStatus.ServerUnreachable)]
		public void Key_check_maps_to_overlay_status(KeyCheck check, OverlayStatus expected) =>
			Assert.Equal(expected, ApiHealth.FromCheck(check));

		[Theory]
		[InlineData(OverlayStatus.Online, "HSJeeves - online")]
		[InlineData(OverlayStatus.ServerUnreachable, "HSJeeves - server unreachable")]
		[InlineData(OverlayStatus.TokenIssue, "HSJeeves - token issue")]
		public void Overlay_text(OverlayStatus status, string text) =>
			Assert.Equal(text, OverlayText.For(status));

		[Fact]
		public void Overlay_is_on_by_default() => Assert.True(new Settings().ShowOverlay);
	}
}
