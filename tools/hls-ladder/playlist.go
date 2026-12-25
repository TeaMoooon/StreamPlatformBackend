package main

import (
	"fmt"
	"net/url"
	"regexp"
	"sort"
	"strconv"
	"strings"
)

// pathPattern matches a MediaMTX publish path: app "live" plus the stream key.
var pathPattern = regexp.MustCompile(`^live/[A-Za-z0-9_-]+$`)

// Rendition is one video track in the viewer's master playlist.
type Rendition struct {
	Name      string
	Width     int
	Height    int
	Bandwidth int
	Codecs    string
	FrameRate float64
}

// ValidStreamPath reports whether MediaMTX gave us a stream-key path.
func ValidStreamPath(path string) bool {
	return pathPattern.MatchString(path)
}

// PlayURL is the enhanced-RTMP playback URL for a path live/{key}.
// gortmplib reads the app from the path and the stream name from the fragment.
func PlayURL(rtmpBase, path string) (*url.URL, error) {
	if !ValidStreamPath(path) {
		return nil, fmt.Errorf("refusing path %q", path)
	}
	base := strings.TrimRight(rtmpBase, "/")
	u, err := url.Parse(base + "/live")
	if err != nil {
		return nil, err
	}
	if u.Scheme != "rtmp" || u.Host == "" {
		return nil, fmt.Errorf("rtmp base must be rtmp://host:port")
	}
	u.Fragment = strings.TrimPrefix(path, "live/")
	u.RawFragment = ""
	return u, nil
}

// RenditionName picks a directory name from the picture height.
// A repeated height gets a numeric suffix so two folders never collide.
func RenditionName(height int, used map[string]struct{}) string {
	base := strconv.Itoa(height)
	if height <= 0 {
		base = "video"
	}
	name := base
	for n := 2; ; n++ {
		if _, taken := used[name]; !taken {
			used[name] = struct{}{}
			return name
		}
		name = fmt.Sprintf("%s-%d", base, n)
	}
}

// BandwidthForHeight is a stable hint for the master playlist.
// The viewer menu uses the picture height. The bandwidth only orders Auto.
// 1440p and taller share 12 Mbps so Auto can prefer them over 1080p.
func BandwidthForHeight(height int) int {
	switch {
	case height >= 1440:
		return 12_000_000
	case height >= 1080:
		return 6_500_000
	case height >= 720:
		return 3_500_000
	case height >= 480:
		return 1_800_000
	case height > 0:
		return height * 4_000
	default:
		return 2_000_000
	}
}

// MasterPlaylist builds the file the player reads.
// Variants are listed from the tallest picture down, so the menu matches the tracks that arrived.
func MasterPlaylist(items []Rendition) string {
	sorted := append([]Rendition(nil), items...)
	sort.SliceStable(sorted, func(i, j int) bool {
		if sorted[i].Height != sorted[j].Height {
			return sorted[i].Height > sorted[j].Height
		}
		if sorted[i].Width != sorted[j].Width {
			return sorted[i].Width > sorted[j].Width
		}
		return sorted[i].Name < sorted[j].Name
	})

	var b strings.Builder
	b.WriteString("#EXTM3U\n")
	b.WriteString("#EXT-X-VERSION:3\n")
	b.WriteString("#EXT-X-INDEPENDENT-SEGMENTS\n\n")
	for _, item := range sorted {
		bandwidth := item.Bandwidth
		if bandwidth <= 0 {
			bandwidth = BandwidthForHeight(item.Height)
		}
		average := bandwidth * 85 / 100
		codecs := item.Codecs
		if codecs == "" {
			codecs = "avc1.640028"
		}
		fmt.Fprintf(&b, "#EXT-X-STREAM-INF:BANDWIDTH=%d,AVERAGE-BANDWIDTH=%d,CODECS=%q,RESOLUTION=%dx%d",
			bandwidth, average, codecs, item.Width, item.Height)
		if item.FrameRate > 0 {
			fmt.Fprintf(&b, ",FRAME-RATE=%.3f", item.FrameRate)
		}
		fmt.Fprintf(&b, "\n%s/main_stream.m3u8\n", item.Name)
	}
	return b.String()
}

// AVC1Codec is the HLS codec string from an H.264 SPS NAL.
func AVC1Codec(sps []byte) string {
	if len(sps) < 4 {
		return "avc1.640028"
	}
	return fmt.Sprintf("avc1.%02x%02x%02x", sps[1], sps[2], sps[3])
}
