# vídeos com nomes genéricos cuja separação depende só dos metadados do MP4
set -e
M=Meta; rm -rf $M; mkdir -p $M/sub
V(){ out="$1"; shift
  ffmpeg -loglevel error -y -f lavfi -i "testsrc2=size=640x360:rate=25:duration=6" -f lavfi -i "sine=frequency=440:duration=6" -shortest -c:v libx264 -preset ultrafast -c:a aac "$@" "$out"
}
# álbum compartilhado + número da faixa (títulos sem relação entre si)
V $M/arquivo_001.mp4 -metadata title="Operação Fronteira" -metadata album="Saga Fronteira" -metadata track=1 -metadata date=2010 -metadata genre="Ação"
V $M/arquivo_002.mp4 -metadata title="Retorno ao Deserto" -metadata album="Saga Fronteira" -metadata track=2 -metadata date=2012 -metadata genre="Ação"
V $M/sub/arquivo_003.mp4 -metadata title="O Último Posto" -metadata album="Saga Fronteira" -metadata track=3 -metadata date=2015
# série (tvsh) + episódio, sem ano: ordem pelo episódio
V $M/clip_a.mp4 -metadata title="O Despertar" -metadata show="Crônicas de Aurora" -metadata episode_sort=2
V $M/clip_b.mp4 -metadata title="A Origem" -metadata show="Crônicas de Aurora" -metadata episode_sort=1
# sem metadados de coleção, mas o título começa pelo nome da coleção
V "$M/Crônicas de Aurora - Especial.mp4"
# agrupamento (©grp) explícito, filme único
V $M/clip_c.mp4 -metadata title="Noite Estrelada" -metadata grouping="Clássicos de Domingo"
# álbum igual ao título: não vira coleção
V $M/clip_d.mp4 -metadata title="Filme Sozinho" -metadata album="Filme Sozinho"
# álbum único e fraco: não vira coleção de 1
V $M/clip_e.mp4 -metadata title="Outro Sozinho" -metadata album="Minhas Gravações"
echo "x" > $M/arquivo_001.srt
ls -R $M
