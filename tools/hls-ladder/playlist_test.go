package main

import (
	"strings"
	"testing"
)

func TestMasterPlaylistOrdersTallestFirst(t *testing.T) {
	text := MasterPlaylist([]Rendition{
		{Name: "480", Width: 852, Height: 480, Bandwidth: 1_800_000, Codecs: "avc1.4d401e,mp4a.40.2"},
		{Name: "1080", Width: 1920, Height: 1080, Bandwidth: 6_500_000, Codecs: "avc1.640028,mp4a.40.2", FrameRate: 30},
		{Name: "720", Width: 1280, Height: 720, Bandwidth: 3_500_000, Codecs: "avc1.64001f,mp4a.40.2"},
	})

	pos := func(part string) int { return strings.Index(text, part) }
	if pos("RESOLUTION=1920x1080") < 0 || pos("RESOLUTION=1280x720") < 0 || pos("RESOLUTION=852x480") < 0 {
		t.Fatalf("missing resolution:\n%s", text)
	}
	if !(pos("1920x1080") < pos("1280x720") && pos("1280x720") < pos("852x480")) {
		t.Fatalf("expected tallest first:\n%s", text)
	}
	if !strings.Contains(text, "1080/main_stream.m3u8") {
		t.Fatalf("missing variant uri:\n%s", text)
	}
	if !strings.Contains(text, "FRAME-RATE=30.000") {
		t.Fatalf("missing frame rate:\n%s", text)
	}
}

func TestPlayURLUsesStreamKeyFragment(t *testing.T) {
	u, err := PlayURL("rtmp://127.0.0.1:1935", "live/live_2_abc")
	if err != nil {
		t.Fatal(err)
	}
	if u.String() != "rtmp://127.0.0.1:1935/live#live_2_abc" {
		t.Fatalf("url %s", u.String())
	}
	if _, err := PlayURL("rtmp://127.0.0.1:1935", "live/../x"); err == nil {
		t.Fatal("expected unsafe path to be rejected")
	}
}

func TestBandwidthForHeightSeparates1440From1080(t *testing.T) {
	if got := BandwidthForHeight(1440); got != 12_000_000 {
		t.Fatalf("1440 bandwidth %d", got)
	}
	if got := BandwidthForHeight(1080); got != 6_500_000 {
		t.Fatalf("1080 bandwidth %d", got)
	}
	if got := BandwidthForHeight(720); got != 3_500_000 {
		t.Fatalf("720 bandwidth %d", got)
	}
}

func TestRenditionNameAvoidsCollisions(t *testing.T) {
	used := map[string]struct{}{}
	if got := RenditionName(1080, used); got != "1080" {
		t.Fatalf("got %s", got)
	}
	if got := RenditionName(1080, used); got != "1080-2" {
		t.Fatalf("got %s", got)
	}
}

func TestAVC1CodecReadsProfile(t *testing.T) {
	if got := AVC1Codec([]byte{0x67, 0x64, 0x00, 0x28}); got != "avc1.640028" {
		t.Fatalf("got %s", got)
	}
	if got := AVC1Codec(nil); got != "avc1.640028" {
		t.Fatalf("got %s", got)
	}
}
