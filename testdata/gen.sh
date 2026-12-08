set -e
F=Filmes; rm -rf $F serve; mkdir -p "$F/Sagas/HP" "$F/Downloads" serve
V(){ # out dur size extra...
  out="$1"; d=$2; s=$3; shift 3
  ffmpeg -loglevel error -y -f lavfi -i "testsrc2=size=$s:rate=25:duration=$d" -f lavfi -i "sine=frequency=440:duration=$d" -shortest "$@" "$out"
}
# capa
ffmpeg -loglevel error -y -f lavfi -i "color=c=0x223366:size=400x600,drawbox=x=40:y=40:w=320:h=520:color=yellow@0.8:t=8" -frames:v 1 cover.jpg
V "$F/Harry.Potter.e.a.Pedra.Filosofal.2001.1080p.BluRay.x264.mp4" 8 1920x1080 -c:v libx264 -preset ultrafast -c:a aac
V "$F/Harry Potter e a Camara Secreta (2002).mkv" 8 1280x720 -c:v libx265 -preset ultrafast -c:a aac
V "$F/Sagas/HP/harry_potter_e_o_prisioneiro_de_azkaban_2004_720p.avi" 8 1280x720 -c:v mpeg4 -q:v 5 -c:a mp3
# Star Wars com titulo so nos metadados + capa embutida
V tmp1.mp4 8 1280x720 -c:v libx264 -preset ultrafast -c:a aac
ffmpeg -loglevel error -y -i tmp1.mp4 -i cover.jpg -map 0 -map 1 -c copy -disposition:v:1 attached_pic -metadata title="Star Wars: Episódio IV - Uma Nova Esperança" -metadata date=1977 -metadata comment="Luke Skywalker se junta à Rebelião." "$F/video_2026-12-07_001.mp4"
V "$F/video_2026-12-07_002.mp4" 8 1280x720 -c:v libx264 -preset ultrafast -c:a aac -metadata title="Star Wars: O Império Contra-Ataca" -metadata date=1980
V "$F/VID_20261207_123456.mp4" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/Shrek.2001.DVDRip.mp4" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/Shrek.2.2004.mp4" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/Toy Story 3.mkv" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/Toy Story.mkv" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/O Resgate 2.mp4" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/O Resgate.mp4" 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V "$F/A Viagem dos Sonhos.webm" 6 640x360 -c:v libvpx-vp9 -deadline realtime -c:a libopus
# filme com 2 audios + legenda embutida + legenda externa .srt
printf '1\n00:00:00,500 --> 00:00:04,000\nLegenda externa em portugues\n\n2\n00:00:04,500 --> 00:00:09,000\nSegunda linha\n' > ext.srt
printf '1\n00:00:00,500 --> 00:00:05,000\nEmbedded English subtitle\n' > emb.srt
ffmpeg -loglevel error -y -f lavfi -i "testsrc2=size=1280x720:rate=25:duration=10" -f lavfi -i "sine=frequency=440:duration=10" -f lavfi -i "sine=frequency=880:duration=10" -i emb.srt \
  -map 0 -map 1 -map 2 -map 3 -c:v libx264 -preset ultrafast -c:a aac -c:s srt -metadata:s:a:0 language=por -metadata:s:a:0 title="Português" -metadata:s:a:1 language=eng -metadata:s:a:1 title="English" -metadata:s:s:0 language=eng \
  "$F/Matrix.1999.Dual.Audio.mkv"
cp ext.srt "$F/Matrix.1999.Dual.Audio.srt"
printf 'WEBVTT\n\n00:00.500 --> 00:04.000\nLegenda VTT\n' > "$F/Shrek.2.2004.vtt"
# arquivos para o servidor de download
V serve/hp4.mp4 8 1280x720 -c:v libx264 -preset ultrafast -c:a aac
V serve/sw6.mp4 8 1280x720 -c:v libx264 -preset ultrafast -c:a aac
V serve/generico.mp4 6 640x360 -c:v libx264 -preset ultrafast -c:a aac
V serve/big.mp4 60 1920x1080 -c:v libx264 -preset ultrafast -b:v 6M -c:a aac
rm -f tmp1.mp4
ls -la $F $F/Sagas/HP serve
