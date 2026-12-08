# Cinemateca

Player e biblioteca de filmes nativo para Windows (C# / WPF / .NET 8), com visual Windows 11 (Mica, tema escuro).

## Recursos
- **Biblioteca**: escaneia pastas recursivamente e observa arquivos novos; lê metadados (título, ano, duração, resolução, codec, capa embutida) via TagLib# e LibVLC; usa o nome do arquivo como alternativa; vídeos genéricos vão para "Não identificados" e podem ser editados.
- **Coleções (sagas)**: agrupamento automático por franquia, coleção do TMDB (chave opcional) ou títulos parecidos, ordenadas por ano/número da sequência; edição manual (mover, criar, renomear, trocar capa).
- **Interface estilo streaming**: Continuar assistindo, Coleções, Adicionados recentemente, busca, páginas de detalhes.
- **Player (LibVLC)**: praticamente qualquer codec, prévia na barra de progresso, velocidade, ±10 s, tela cheia, legendas .srt/.vtt externas e faixas embutidas, retomar de onde parou e tocar o próximo da coleção.
- **Baixar**: cole vários links diretos de MP4, downloads paralelos com limite configurável, retomada, até 3 tentativas, aviso de link expirado, nome opcional por link, entra sozinho na biblioteca; continua na bandeja com notificação do Windows.

## Compilar
Requer o .NET 8 SDK.

```powershell
dotnet build Cinemateca.sln
dotnet run --project tests/Cinemateca.Tests   # testes (gera vídeos com testdata/gen.sh + ffmpeg)
```

Exe portátil (arquivo único, sem instalação):

```powershell
dotnet publish src/Cinemateca -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true
```

> Dica: se o caminho do projeto for muito longo, compile a partir de um caminho curto (ex.: `C:\src\Cinemateca`), senão os plugins do VLC podem falhar ao carregar.

Os dados do app ficam em `%LOCALAPPDATA%\Cinemateca` (ou na pasta indicada pela variável `CINEMATECA_DATA`).
