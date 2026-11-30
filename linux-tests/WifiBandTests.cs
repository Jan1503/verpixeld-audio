using VerpixeldAudio;
using Xunit;

namespace VerpixeldAudio.Tests;

public class WifiBandTests
{
    [Theory]
    // The reTerminal's case: 5 GHz 42 %, 2.4 GHz 65 % -> 2.4 GHz.
    [InlineData(true, 42, 65, 42, false, WifiService.BandMove.To24)]
    // 5 GHz weak, but 2.4 GHz not clearly better: stay.
    [InlineData(true, 42, 50, 42, false, WifiService.BandMove.Stay)]
    // 5 GHz fine: stay.
    [InlineData(true, 70, 90, 70, false, WifiService.BandMove.Stay)]
    // Pinned to 2.4 GHz and 5 GHz strong again: back to automatic.
    [InlineData(false, 65, 65, 75, true, WifiService.BandMove.BackToAuto)]
    // Pinned, 5 GHz still middling: stay on 2.4 GHz.
    [InlineData(false, 65, 65, 55, true, WifiService.BandMove.Stay)]
    public void Weak_5_GHz_moves_to_2_4(bool on5, int signal, int best24, int best5, bool pinned, WifiService.BandMove expected) =>
        Assert.Equal(expected, WifiService.Decide(on5, signal, best24, best5, pinned));
}
