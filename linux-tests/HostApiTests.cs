using VerpixeldAudio;
using Xunit;

namespace VerpixeldAudio.Tests;

public class HostApiTests
{
    [Theory]
    [InlineData("", "https://10.0.0.4:5006", "https://10.0.0.4:5006")]
    [InlineData("", "https://10.0.0.4:5006/wall/hallway", "https://10.0.0.4:5006/wall/hallway")]
    [InlineData("https://nas:5006", null, "https://nas:5006")]
    [InlineData("https://nas:5006", "https://10.0.0.4:5001", "https://nas:5006")]
    [InlineData("https://nas:5006", "https://10.0.0.4:5001/wall/hallway", "https://nas:5006/wall/hallway")]
    [InlineData("https://nas:5006/wall/living", "https://10.0.0.4:5001/wall/hallway", "https://nas:5006/wall/hallway")]
    [InlineData("", null, null)]
    public void An_address_by_hand_replaces_the_computer_not_the_wall(string byHand, string? sent, string? expected) =>
        Assert.Equal(expected, HostApi.Combine(byHand, sent));
}
