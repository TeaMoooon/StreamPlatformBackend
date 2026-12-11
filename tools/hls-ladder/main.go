// Command streamplatform-hls-ladder copies every incoming video track into its own HLS rendition.
// The viewer then picks a height from index.m3u8. Picture bytes are not re-encoded.
package main

import (
	"context"
	"fmt"
	"log"
	"os"
	"os/signal"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"time"

	"github.com/bluenviron/gohlslib/v2"
	hlscodecs "github.com/bluenviron/gohlslib/v2/pkg/codecs"
	"github.com/bluenviron/gortmplib"
	rtmpcodecs "github.com/bluenviron/gortmplib/pkg/codecs"
	"github.com/bluenviron/mediacommon/v2/pkg/codecs/h264"
)

const (
	defaultHLSRoot = "/var/www/streamplatform"
	defaultRTMP    = "rtmp://127.0.0.1:1935"
	segmentCount   = 10
	readDeadline   = 20 * time.Second
)

func main() {
	log.SetFlags(0)
	path := os.Getenv("MTX_PATH")
	if !ValidStreamPath(path) {
		log.Printf("hls-ladder: ignore path %q", path)
		os.Exit(0)
	}

	ctx, stop := signal.NotifyContext(context.Background(), syscall.SIGINT, syscall.SIGTERM)
	defer stop()

	if err := run(ctx, path); err != nil && ctx.Err() == nil {
		log.Printf("hls-ladder: %s: %v", path, err)
		os.Exit(1)
	}
}

func run(ctx context.Context, path string) error {
	root := getenv("HLS_ROOT", defaultHLSRoot)
	outDir := filepath.Join(root, filepath.FromSlash(path))
	if err := os.MkdirAll(outDir, 0o755); err != nil {
		return err
	}
	if err := cleanOutput(outDir); err != nil {
		return err
	}

	play, err := PlayURL(getenv("RTMP_BASE", defaultRTMP), path)
	if err != nil {
		return err
	}

	client := &gortmplib.Client{URL: play}
	if err := client.Initialize(ctx); err != nil {
		return fmt.Errorf("play: %w", err)
	}
	defer client.Close()
	go func() {
		<-ctx.Done()
		client.Close()
	}()

	_ = client.NetConn().SetReadDeadline(time.Now().Add(readDeadline))
	reader := &gortmplib.Reader{Conn: client}
	if err := reader.Initialize(); err != nil {
		return fmt.Errorf("tracks: %w", err)
	}

	sinks, err := openSinks(outDir, reader)
	if err != nil {
		return err
	}
	defer func() {
		for _, sink := range sinks {
			sink.mux.Close()
		}
	}()

	names := make([]string, len(sinks))
	for i, sink := range sinks {
		names[i] = fmt.Sprintf("%dx%d", sink.width, sink.height)
	}
	log.Printf("hls-ladder: %s tracks %s", path, strings.Join(names, ", "))

	var audio *rtmpcodecs.MPEG4Audio
	var audioTrack *gortmplib.Track
	for _, track := range reader.Tracks() {
		if codec, ok := track.Codec.(*rtmpcodecs.MPEG4Audio); ok && codec.Config != nil && codec.Config.SampleRate > 0 {
			audio = codec
			audioTrack = track
			break
		}
	}
	if audioTrack != nil {
		clock := audio.Config.SampleRate
		reader.OnDataMPEG4Audio(audioTrack, func(pts time.Duration, au []byte) {
			ticks := durationToTicks(pts, clock)
			now := time.Now()
			for _, sink := range sinks {
				if sink.audio == nil {
					continue
				}
				if err := sink.mux.WriteMPEG4Audio(sink.audio, now, ticks, [][]byte{au}); err != nil {
					log.Printf("hls-ladder: %s audio: %v", path, err)
				}
			}
		})
	}

	masterPath := filepath.Join(outDir, "index.m3u8")
	published := false
	var masterWritten time.Time
	for {
		if ctx.Err() != nil {
			return nil
		}
		// The viewer client treats a playlist older than 15s as a leftover.
		// Variant playlists move on every segment. The master is rewritten on
		// the same cadence so its modification time stays current too.
		if renditionsReady(sinks) && (!published || time.Since(masterWritten) >= 2*time.Second) {
			if err := writeMaster(masterPath, sinks); err != nil {
				return err
			}
			masterWritten = time.Now()
			if !published {
				log.Printf("hls-ladder: %s playlist %s", path, masterPath)
			}
			published = true
		}
		_ = client.NetConn().SetReadDeadline(time.Now().Add(readDeadline))
		if err := reader.Read(); err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return err
		}
	}
}

type sink struct {
	mux    *gohlslib.Muxer
	video  *gohlslib.Track
	audio  *gohlslib.Track
	name   string
	width  int
	height int
	codecs string
	fps    float64
}

func openSinks(outDir string, reader *gortmplib.Reader) ([]*sink, error) {
	var audio *rtmpcodecs.MPEG4Audio
	for _, track := range reader.Tracks() {
		if codec, ok := track.Codec.(*rtmpcodecs.MPEG4Audio); ok && codec.Config != nil && codec.Config.SampleRate > 0 {
			audio = codec
			break
		}
	}

	used := map[string]struct{}{}
	var sinks []*sink
	for _, track := range reader.Tracks() {
		h264codec, ok := track.Codec.(*rtmpcodecs.H264)
		if !ok {
			continue
		}
		width, height, fps := pictureSize(h264codec.SPS)
		name := RenditionName(height, used)
		dir := filepath.Join(outDir, name)
		if err := os.MkdirAll(dir, 0o755); err != nil {
			return nil, err
		}

		video := &gohlslib.Track{
			Codec: &hlscodecs.H264{
				SPS: append([]byte(nil), h264codec.SPS...),
				PPS: append([]byte(nil), h264codec.PPS...),
			},
			ClockRate: 90000,
		}
		tracks := []*gohlslib.Track{video}
		var audioTrack *gohlslib.Track
		codecs := AVC1Codec(h264codec.SPS)
		if audio != nil {
			audioTrack = &gohlslib.Track{
				Codec:     &hlscodecs.MPEG4Audio{Config: *audio.Config},
				ClockRate: audio.Config.SampleRate,
			}
			tracks = append(tracks, audioTrack)
			codecs += fmt.Sprintf(",mp4a.40.%d", int(audio.Config.Type))
		}

		mux := &gohlslib.Muxer{
			Tracks:             tracks,
			Variant:            gohlslib.MuxerVariantMPEGTS,
			SegmentCount:       segmentCount,
			SegmentMinDuration: 2 * time.Second,
			Directory:          dir,
			OnEncodeError: func(err error) {
				log.Printf("hls-ladder: %s: %v", name, err)
			},
		}
		if err := mux.Start(); err != nil {
			return nil, fmt.Errorf("%s: %w", name, err)
		}

		current := &sink{
			mux:    mux,
			video:  video,
			audio:  audioTrack,
			name:   name,
			width:  width,
			height: height,
			codecs: codecs,
			fps:    fps,
		}
		sinks = append(sinks, current)
		src := track
		reader.OnDataH264(src, func(pts, _ time.Duration, au [][]byte) {
			if err := current.mux.WriteH264(current.video, time.Now(), durationToTicks(pts, 90000), au); err != nil {
				log.Printf("hls-ladder: %s video: %v", current.name, err)
			}
		})
	}
	if len(sinks) == 0 {
		return nil, fmt.Errorf("no H.264 track")
	}
	return sinks, nil
}

func pictureSize(spsNAL []byte) (width, height int, fps float64) {
	var sps h264.SPS
	if err := sps.Unmarshal(spsNAL); err != nil {
		return 0, 0, 0
	}
	return sps.Width(), sps.Height(), sps.FPS()
}

func renditionsReady(sinks []*sink) bool {
	for _, sink := range sinks {
		info, err := os.Stat(filepath.Join(sink.mux.Directory, "main_stream.m3u8"))
		if err != nil || info.Size() == 0 {
			return false
		}
	}
	return true
}

func writeMaster(path string, sinks []*sink) error {
	items := make([]Rendition, len(sinks))
	for i, sink := range sinks {
		items[i] = Rendition{
			Name:      sink.name,
			Width:     sink.width,
			Height:    sink.height,
			Bandwidth: BandwidthForHeight(sink.height),
			Codecs:    sink.codecs,
			FrameRate: sink.fps,
		}
	}
	body := MasterPlaylist(items)
	tmp := path + ".tmp"
	if err := os.WriteFile(tmp, []byte(body), 0o644); err != nil {
		return err
	}
	return os.Rename(tmp, path)
}

func cleanOutput(dir string) error {
	entries, err := os.ReadDir(dir)
	if err != nil {
		return err
	}
	for _, entry := range entries {
		name := entry.Name()
		target := filepath.Join(dir, name)
		if entry.IsDir() {
			if renditionDirName(name) {
				if err := os.RemoveAll(target); err != nil {
					return err
				}
			}
			continue
		}
		if strings.HasSuffix(name, ".m3u8") || strings.HasSuffix(name, ".ts") || strings.HasSuffix(name, ".mp4") {
			if err := os.Remove(target); err != nil && !os.IsNotExist(err) {
				return err
			}
		}
	}
	return nil
}

func renditionDirName(name string) bool {
	if name == "video" || strings.HasPrefix(name, "video-") {
		return true
	}
	dash := strings.IndexByte(name, '-')
	head := name
	if dash >= 0 {
		head = name[:dash]
		if _, err := strconv.Atoi(name[dash+1:]); err != nil {
			return false
		}
	}
	if head == "" {
		return false
	}
	_, err := strconv.Atoi(head)
	return err == nil
}

func durationToTicks(d time.Duration, clock int) int64 {
	if clock <= 0 {
		clock = 90000
	}
	return int64(d) * int64(clock) / int64(time.Second)
}

func getenv(key, fallback string) string {
	if value := strings.TrimSpace(os.Getenv(key)); value != "" {
		return value
	}
	return fallback
}
