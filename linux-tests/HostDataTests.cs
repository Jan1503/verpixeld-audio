using PixTone;
using VerpixeldAudio;
using Xunit;

namespace VerpixeldAudio.Tests;

/// <summary>The panel reads what verpixeld builds with PixToneProtocol: round trips through the real builders.</summary>
public class HostDataTests
{
    [Fact]
    public void Settings_come_through_including_the_panel_share()
    {
        var h = new HostData();
        var flags = PanelFlags.Shuffle | PanelFlags.WallOn | PanelFlags.Visualizer;
        Assert.True(h.Apply(PixToneProtocol.SettingsPacket(flags, 42, 30, -120, 7 * 60 + 15, 0x1F, 35)));
        Assert.Equal(flags, h.Flags);
        Assert.Equal(42, h.WallBrightness);
        Assert.Equal(30, h.SleepMinutes);
        Assert.Equal(-120, h.SyncMs);
        Assert.Equal(435, h.AlarmMinute);
        Assert.Equal(0x1F, h.AlarmDays);
        Assert.Equal(35, h.PanelBrightness);

        h.Apply(PixToneProtocol.SettingsPacket(flags, 42, 0, 0));
        Assert.Equal(-1, h.PanelBrightness);
        Assert.Equal(-1, h.AlarmMinute);
    }

    [Fact]
    public void Play_state_and_position_count_on()
    {
        var h = new HostData();
        h.Apply(PixToneProtocol.PlayPacket(PlayState.Playing, PlayFlags.CanSeek | PlayFlags.HasNext, 10_000, 200_000));
        Assert.Equal(PlayState.Playing, h.State);
        Assert.Equal(PlayFlags.CanSeek | PlayFlags.HasNext, h.PlayFlags);
        Assert.Equal(200_000u, h.DurationMs);
        Assert.InRange(h.ExpectedPositionMs(), 10_000u, 11_000u);
    }

    [Fact]
    public void A_list_in_two_pieces_is_complete_only_with_both()
    {
        var h = new HostData();
        var names = Enumerable.Range(1, 55).Select(i => $"Station {i} äöü").ToList();
        var packets = PixToneProtocol.ListPackets(PanelList.Radio, 7, names, 3).ToList();
        Assert.Equal(2, packets.Count);

        h.Apply(packets[0]);
        Assert.Empty(h.List(2).Complete);
        h.Apply(packets[1]);
        var list = h.List(2);
        Assert.Equal(names, list.Complete);
        Assert.Equal(7, list.Generation);
        Assert.Equal(3, list.Active);
    }

    [Fact]
    public void Cover_is_assembled_and_cleared()
    {
        var h = new HostData();
        var rgb = new byte[80 * 80 * 2];
        new Random(1).NextBytes(rgb);
        const int chunk = PixToneProtocol.PictureChunkBytes;
        var count = (byte)((rgb.Length + chunk - 1) / chunk);
        var fired = 0;
        h.CoverChanged += () => fired++;
        for (byte i = 0; i < count; i++)
            h.Apply(PixToneProtocol.CoverChunk(i, count, rgb.AsSpan(i * chunk, Math.Min(chunk, rgb.Length - i * chunk))));
        Assert.Equal(rgb, h.Cover);
        Assert.Equal(1, fired);

        h.Apply(PixToneProtocol.CoverClear());
        Assert.Null(h.Cover);
        Assert.Equal(2, fired);
    }

    [Fact]
    public void Wall_picture_rows_are_assembled()
    {
        var h = new HostData();
        const int width = 320, height = 160, originY = 0, rows = 160;
        var packed = new byte[width * rows * 2];
        new Random(2).NextBytes(packed);
        const int chunk = PixToneProtocol.PictureChunkBytesFast;
        var count = (byte)((packed.Length + chunk - 1) / chunk);
        for (byte i = 0; i < count; i++)
        {
            var n = Math.Min(chunk, packed.Length - i * chunk);
            h.Apply(PixToneProtocol.PictureChunk(9, i, count, originY, rows, width, height, chunk,
                packed.AsSpan(i * chunk, n)));
        }
        var p = Assert.IsType<HostData.Picture>(h.LastPicture);
        Assert.Equal(width, p.Width);
        Assert.Equal(height, p.Height);
        Assert.Equal(rows, p.Rows);
        Assert.Equal(packed, p.Rgb565);
    }

    [Fact]
    public void Title_clock_fill_and_volume()
    {
        var h = new HostData();
        (int, bool)? vol = null;
        h.VolumeRequested += (v, m) => vol = (v, m);
        h.Apply(PixToneProtocol.TitlePacket("Radio Bob – Rock"));
        h.Apply(PixToneProtocol.ClockPacket(21, 5, 9));
        h.Apply(PixToneProtocol.FillPacket(true));
        h.Apply(PixToneProtocol.VolumePacket(33, true));
        Assert.Equal("Radio Bob – Rock", h.Title);
        Assert.Equal((21, 5, 9), h.Clock);
        Assert.True(h.Fill);
        Assert.Equal((33, true), vol);
    }

    [Fact]
    public void Settings_are_cleaned()
    {
        var s = new PanelSettings { Volume = 300, ScreenBrightness = 0, Keys = ["volup", "bogus"] }.Clean();
        Assert.Equal(100, s.Volume);
        Assert.Equal(5, s.ScreenBrightness);
        Assert.Equal(["volup", "none", "none", "none"], s.Keys);
    }

    [Fact]
    public void Spectrum_shows_a_tone_in_its_band()
    {
        var sp = new Spectrum();
        var block = new float[48000 / 10];
        for (var i = 0; i < block.Length; i++) block[i] = 0.5f * MathF.Sin(2 * MathF.PI * 1000 * i / 48000f);
        sp.Feed(block);
        var levels = sp.Snapshot();
        var loudest = Array.IndexOf(levels, levels.Max());
        // 1 kHz sits about halfway up a 40 Hz..16 kHz log scale.
        Assert.InRange(loudest, 12, 17);
        Assert.True(levels[0] < levels[loudest] / 2);
    }
}

public class MoreHostDataTests
{
    [Fact]
    public void Layouts_carry_the_default_entry()
    {
        var h = new HostData();
        h.Apply(PixToneProtocol.ListPackets(PanelList.Layouts, 2, ["Clock", "Wall", "Night"], 0, 2).Single());
        Assert.Equal(2, h.List(3).Default);
        h.Apply(PixToneProtocol.ListPackets(PanelList.Layouts, 2, ["Clock", "Wall", "Night"], 0).Single());
        Assert.Equal(-1, h.List(3).Default);
    }

    [Theory]
    [InlineData(0, 0.2)]
    [InlineData(1, 0.2)]
    [InlineData(300, 1.0)]
    [InlineData(5000, 1.0)]
    public void Light_share_runs_from_the_minimum_to_full(double lux, double expected) =>
        Assert.Equal(expected, Board.LightShare(lux, 0.2), 3);

    [Fact]
    public void Light_share_rises_with_the_room()
    {
        Assert.True(Board.LightShare(10, 0.2) < Board.LightShare(50, 0.2));
        Assert.True(Board.LightShare(50, 0.2) < Board.LightShare(200, 0.2));
    }

    [Fact]
    public void Jpeg_pieces_are_assembled_in_any_order()
    {
        var h = new HostData();
        var file = new byte[5000];
        new Random(3).NextBytes(file);
        var chunks = PixToneProtocol.JpegChunks(7, 512, 128, file).ToList();
        Assert.Equal(4, chunks.Count);
        var fired = 0;
        h.JpegChanged += () => fired++;
        foreach (var c in chunks.AsEnumerable().Reverse()) h.Apply(c);
        var j = Assert.IsType<HostData.JpegPicture>(h.LastJpeg);
        Assert.Equal((512, 128), (j.Width, j.Height));
        Assert.Equal(file, j.Data);
        Assert.Equal(1, fired);
    }

    [Fact]
    public void Api_address_comes_through_and_junk_is_ignored()
    {
        var h = new HostData();
        h.Apply(PixToneProtocol.ApiPacket("https://192.168.10.64:5006"));
        Assert.Equal("https://192.168.10.64:5006", h.HostUrl);
        h.Apply(PixToneProtocol.ApiPacket("javascript:alert(1)"));
        Assert.Equal("https://192.168.10.64:5006", h.HostUrl);
    }

    [Fact]
    public void Settings_clean_addresses_and_screensaver()
    {
        var s = new PanelSettings { VerpixeldUrl = " https://192.168.10.64:5006/ ", SaverMode = "bogus" }.Clean();
        Assert.Equal("https://192.168.10.64:5006", s.VerpixeldUrl);
        Assert.Equal("auto", s.SaverMode);
    }

    [Fact]
    public void Long_names_win_when_complete()
    {
        var h = new HostData();
        var names = Enumerable.Range(1, 20)
            .Select(i => $"Ferry Corsten live at A State of Trance {i} – the long version").ToList();
        foreach (var p in PixToneProtocol.ListPackets(PanelList.Favorites, 4, names, -1)) h.Apply(p);
        Assert.All(h.List(1).Complete, n => Assert.True(n.Length < 28));
        var longPackets = PixToneProtocol.LongListPackets(PanelList.Favorites, 4, names, -1).ToList();
        Assert.Equal(2, longPackets.Count);
        h.Apply(longPackets[0]);
        Assert.All(h.List(1).Complete, n => Assert.True(n.Length < 28)); // not all long ones yet
        h.Apply(longPackets[1]);
        Assert.Equal(names, h.List(1).Complete);
        // The short list repeating every few seconds does not undo the long names.
        foreach (var p in PixToneProtocol.ListPackets(PanelList.Favorites, 4, names, -1)) h.Apply(p);
        Assert.Equal(names, h.List(1).Complete);
    }

    [Fact]
    public void Nmcli_terse_lines_split_with_escapes()
    {
        Assert.Equal(["*", "My:Net", "70", "WPA2"], WifiService.SplitTerse(@"*:My\:Net:70:WPA2"));
        Assert.Equal(["", "a\\b", "", ""], WifiService.SplitTerse(@":a\\b::"));
    }

    [Fact]
    public void Alert_comes_through_and_goes_with_kind_none()
    {
        var h = new HostData();
        Assert.True(h.Apply(PixToneProtocol.AlertPacket(7, 1, 1 | 2 | (2 << 2), "Front door")));
        Assert.Equal(1, h.AlertNow);
        Assert.Equal(7u, h.AlertId);
        Assert.Equal("Front door", h.AlertText);
        Assert.Equal(2, (h.AlertFlags >> 2) & 3);
        Assert.True(h.Apply(PixToneProtocol.AlertPacket(7, 0, 0, "")));
        Assert.Equal(0, h.AlertNow);
    }

    [Fact]
    public void Alive_packet_carries_the_uptime()
    {
        var b = PixToneProtocol.AlivePacket(1234);
        Assert.Equal(PixToneProtocol.MagicAlive, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b));
        Assert.Equal("VALV", System.Text.Encoding.ASCII.GetString(b, 0, 4));
        Assert.Equal(1234u, System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4)));
    }
}
