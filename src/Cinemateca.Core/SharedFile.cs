namespace Cinemateca.Core;

/// <summary>
/// Acesso somente leitura aos arquivos de vídeo da biblioteca. O app não move, renomeia nem apaga esses
/// arquivos. Só há duas gravações permitidas: a avaliação em estrelas (ShellProperties.WriteRating, para o
/// Explorer mostrar a mesma "Classificação") e a capa embutida (CoverEmbedder, ffmpeg sem recodificar).
/// Fora isso, abre sempre com FileShare.ReadWrite | FileShare.Delete para não atrapalhar outros
/// programas (ffmpeg, Explorer, cópias), que podem regravar/substituir o arquivo enquanto ele é lido.
/// </summary>
public static class SharedFile
{
    public const FileShare Share = FileShare.ReadWrite | FileShare.Delete;

    public static FileStream OpenRead(string path, int bufferSize = 4096) =>
        new(path, FileMode.Open, FileAccess.Read, Share, bufferSize, FileOptions.RandomAccess);

    /// <summary>Abstração do TagLib# somente leitura e com compartilhamento total (salvar é impossível).</summary>
    public sealed class TagLibReader : TagLib.File.IFileAbstraction
    {
        readonly string _path;
        public TagLibReader(string path) { _path = path; }
        public string Name => _path;
        public Stream ReadStream => OpenRead(_path);
        public Stream WriteStream => throw new UnauthorizedAccessException("O Cinemateca não grava em arquivos de vídeo.");
        public void CloseStream(Stream stream) => stream?.Dispose();
    }
}
