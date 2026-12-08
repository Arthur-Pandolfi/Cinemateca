using Cinemateca.Core;
using Cinemateca.Tests;

if (args.Length > 0 && args[0] == "serve")
{
    var srv = new TestServer(args[1], int.Parse(args[2]));
    Console.WriteLine($"Servidor em http://127.0.0.1:{srv.Port}/vauth/...");
    await Task.Delay(-1);
}

if (args.Length > 0 && args[0] == "diag")
{
    AppPaths.Init(Path.Combine(Path.GetTempPath(), "cine_diag"));
    if (args.Length > 2 && args[2] == "parseonly") { for (int i = 0; i < 5; i++) { var x = await MetadataReader.ReadAsync(args[1]); Console.WriteLine("p" + x.Width); } return 0; }
    if (args.Length > 2 && args[2] == "thumbonly") { for (int i = 0; i < 3; i++) { var x = await ThumbnailService.GrabAsync(args[1], 1, 640, 360); Console.WriteLine("t" + (x != null)); } return 0; }
    Console.WriteLine("parse..."); var md = await MetadataReader.ReadAsync(args[1]);
    Console.WriteLine($"  {md.Title} {md.Duration} {md.Width}x{md.Height} {md.VideoCodec} {md.AudioCodec} a={md.AudioTracks} s={md.SubtitleTracks}");
    Console.WriteLine("thumb...");
    var t = await ThumbnailService.CreateAsync(args[1], Path.Combine(Path.GetTempPath(), "cine_diag", "t.jpg"), md.Duration, md.Width, md.Height);
    Console.WriteLine("  " + t);
    return 0;
}
int fails = 0, passes = 0;
void Check(bool ok, string what) { if (ok) { passes++; Console.WriteLine("  OK   " + what); } else { fails++; Console.ForegroundColor = ConsoleColor.Red; Console.WriteLine("  FAIL " + what); Console.ResetColor(); } }

Console.WriteLine("== TitleParser ==");
void P(string file, string title, int? year, bool generic = false)
{
    var r = TitleParser.Parse(file);
    Check(r.IsGeneric == generic && (generic || (r.Title == title && r.Year == year)), $"{file} => '{r.Title}' {r.Year} generic={r.IsGeneric}");
}
P("Harry.Potter.e.a.Pedra.Filosofal.2001.1080p.mp4", "Harry Potter e a Pedra Filosofal", 2001);
P("harry_potter_e_o_prisioneiro_de_azkaban_2004_720p.avi", "Harry Potter e o Prisioneiro de Azkaban", 2004);
P("Harry Potter e a Camara Secreta (2002).mkv", "Harry Potter e a Camara Secreta", 2002);
P("The.Matrix.1999.1080p.BluRay.x264-GROUP.mkv", "The Matrix", 1999);
P("2001 Uma Odisseia no Espaco (1968).mkv", "2001 Uma Odisseia no Espaco", 1968);
P("Blade.Runner.2049.2017.2160p.mkv", "Blade Runner 2049", 2017);
P("Toy Story 3.mkv", "Toy Story 3", null);
P("Velozes.e.Furiosos.7.2015.DUBLADO.mp4", "Velozes e Furiosos 7", 2015);
P("[YTS] Interstellar (2014) [1080p].mp4", "Interstellar", 2014);
P("video_2026-12-07_001.mp4", "", null, true);
P("VID_20261207_123456.mp4", "", null, true);
P("download (3).mp4", "", null, true);
P("a3f9c2e1-77b0-4c1e-9d55-0f0e1d2c3b4a.mp4", "", null, true);
P("20261207_221530.mp4", "", null, true);
Check(TitleParser.SequenceOf("Rocky II") == 2, "Rocky II = 2");
Check(TitleParser.SequenceOf("Star Wars: Episódio IV - Uma Nova Esperança") == 4, "Episódio IV = 4");
Check(TitleParser.SequenceOf("Toy Story 3") == 3, "Toy Story 3 = 3");
Check(!TitleParser.IsGoodMetadataTitle("video_2026-12-07_001", @"c:\x\video_2026-12-07_001.mp4"), "título genérico dos metadados rejeitado");
Check(TitleParser.IsGoodMetadataTitle("Star Wars: O Império Contra-Ataca", @"c:\x\video_2.mp4"), "título bom dos metadados aceito");
Check(!TitleParser.IsGoodMetadataTitle("www.site.com - Filme", @"c:\x\a.mp4"), "título com site rejeitado");

Console.WriteLine("== Franquias ==");
void F(string t, string? fr) { var r = FranchiseCatalog.Match(t); Check(r == fr, $"{t} => {r}"); }
F("Star Wars: O Império Contra-Ataca", "Star Wars");
F("Harry Potter e as Relíquias da Morte - Parte 2", "Harry Potter");
F("O Senhor dos Anéis: A Sociedade do Anel", "O Senhor dos Anéis");
F("Velozes & Furiosos 8", "Velozes e Furiosos");
F("Fast & Furious 6", "Velozes e Furiosos");
F("Homem-Aranha: Sem Volta para Casa", "Marvel");
F("Homem-Aranha 2", "Homem-Aranha");
F("Vingadores: Ultimato", "Marvel");
F("Homem de Ferro 3", "Marvel");
F("Interestelar", null);
F("De Volta para o Futuro II", "De Volta para o Futuro");

Console.WriteLine("== Coleções (unitário) ==");
{
    var d = new LibraryData();
    Movie M(string t, int? y) => new() { Title = t, Year = y, SequenceNumber = TitleParser.SequenceOf(t), FilePath = $@"c:\f\{t}.mp4" };
    d.Movies.AddRange(new[] { M("Star Wars: O Retorno de Jedi", 1983), M("Star Wars: Uma Nova Esperança", 1977), M("Star Wars: O Império Contra-Ataca", 1980),
        M("Shrek Terceiro", 2007), M("Shrek", 2001), M("Meu Filme Solo", 2010), M("Os Caçadores 2", null), M("Os Caçadores", null), M("Duna", 2021), M("Duna: Parte Dois", 2024) });
    CollectionBuilder.Rebuild(d);
    var sw = d.Collections.FirstOrDefault(c => c.Name == "Star Wars");
    Check(sw != null && sw.Movies.Select(m => m.Year).SequenceEqual(new int?[] { 1977, 1980, 1983 }), "Star Wars ordenado por ano");
    var sh = d.Collections.FirstOrDefault(c => c.Name == "Shrek");
    Check(sh != null && sh.Movies.Count == 2 && sh.Movies[0].Title == "Shrek", "Shrek agrupado");
    var ca = d.Collections.FirstOrDefault(c => c.Movies.Any(m => m.Title == "Os Caçadores"));
    Check(ca != null && ca.Movies[0].Title == "Os Caçadores" && ca.Name == "Os Caçadores", $"Os Caçadores por similaridade ({ca?.Name})");
    Check(d.Movies.First(m => m.Title == "Meu Filme Solo").CollectionId == null, "Filme solo sem coleção");
    Check(d.Collections.Any(c => c.Name == "Duna" && c.Movies.Count == 2), "Duna agrupado");
    Check(d.Collections.Count == 4, $"4 coleções (tem {d.Collections.Count}: {string.Join(", ", d.Collections.Select(c => c.Name))})");
}

Console.WriteLine("== Biblioteca (integração com vídeos reais) ==");
var root = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(AppContext.BaseDirectory, @"..\..\..\..\..\testdata"));
var work = Path.Combine(Path.GetTempPath(), "cinemateca_test_" + DateTime.Now.Ticks);
var lib = Path.Combine(work, "Filmes");
CopyDir(Path.Combine(root, "Filmes"), lib);
AppPaths.Init(Path.Combine(work, "data"));
var svc = new LibraryService();
svc.Load();
svc.Settings.LibraryFolders.Add(lib);
svc.Settings.DownloadFolder = Path.Combine(lib, "Downloads");
var sw0 = System.Diagnostics.Stopwatch.StartNew();
int added = await svc.ScanAsync();
Console.WriteLine($"  {added} arquivos analisados em {sw0.Elapsed.TotalSeconds:0.0}s");
svc.StartWatching();
void Dump()
{
    foreach (var m in svc.GetMovies().OrderBy(m => m.Title))
        Console.WriteLine($"    - {m.Title,-45} {m.Year,-5} {m.DurationText,-6} {m.ResolutionText,-6} {m.VideoCodec,-11} src={m.TitleSource,-8} col={svc.CollectionOf(m)?.Name ?? "-",-20} thumb={(m.ThumbnailPath != null && File.Exists(m.ThumbnailPath) ? "sim" : "NÃO")} capa={(m.PosterPath != null ? "sim" : "-")}{(m.Unidentified ? "  [NÃO IDENTIFICADO]" : "")}");
    foreach (var c in svc.GetCollections())
        Console.WriteLine($"    * Coleção {c.Name}: {string.Join(" → ", c.Movies.Select(m => m.Title + (m.Year != null ? $" ({m.Year})" : "")))}");
}
Dump();
var movies = svc.GetMovies();
Check(movies.Count == 14, $"14 filmes (tem {movies.Count})");
var hp = svc.GetCollections().FirstOrDefault(c => c.Name == "Harry Potter");
Check(hp != null && hp.Movies.Select(m => m.Year).SequenceEqual(new int?[] { 2001, 2002, 2004 }), "Harry Potter: 3 filmes em ordem (inclui subpasta)");
var swc = svc.GetCollections().FirstOrDefault(c => c.Name == "Star Wars");
Check(swc != null && swc.Movies.Count == 2 && swc.Movies[0].Year == 1977, "Star Wars identificado pelos metadados de arquivos genéricos");
var sw1 = movies.First(m => m.FilePath.EndsWith("video_2026-12-07_001.mp4"));
Check(sw1.PosterPath != null && File.Exists(sw1.PosterPath), "capa embutida extraída");
Check(sw1.Synopsis?.Contains("Luke") == true, "sinopse dos metadados");
Check(movies.Single(m => m.FilePath.EndsWith("VID_20261207_123456.mp4")).Unidentified, "VID_... em Não identificados");
Check(movies.All(m => m.ThumbnailPath != null && File.Exists(m.ThumbnailPath)), "todas as miniaturas geradas");
Check(movies.All(m => m.DurationSeconds > 5), "durações lidas");
var hp1 = movies.First(m => m.Year == 2001 && m.Title.StartsWith("Harry"));
Check(hp1.Width == 1920 && hp1.Height == 1080 && hp1.VideoCodec == "H.264", $"resolução/codec ({hp1.Width}x{hp1.Height} {hp1.VideoCodec})");
Check(movies.First(m => m.Title.Contains("Camara")).VideoCodec == "H.265/HEVC", "HEVC detectado no mkv");
var ts = svc.GetCollections().FirstOrDefault(c => c.Name == "Toy Story");
Check(ts != null && ts.Movies[0].Title == "Toy Story" && ts.Movies[1].Title == "Toy Story 3", "Toy Story ordenado pela sequência");
Check(svc.GetCollections().Any(c => c.Name == "Resgate" || c.Name == "O Resgate"), "O Resgate agrupado por similaridade");
Check(svc.GetCollections().Any(c => c.Name == "Shrek" && c.Movies.Count == 2), "Shrek agrupado");

Console.WriteLine("== Observação de pasta (arquivo novo) ==");
var newFile = Path.Combine(lib, "Novos", "Star.Wars.Episodio.VI.O.Retorno.de.Jedi.1983.mp4");
Directory.CreateDirectory(Path.GetDirectoryName(newFile)!);
File.Copy(Path.Combine(root, "serve", "sw6.mp4"), newFile);
Movie? appeared = null;
for (int i = 0; i < 60 && appeared == null; i++) { await Task.Delay(500); appeared = svc.FindByPath(newFile); }
Check(appeared != null && svc.CollectionOf(appeared)?.Name == "Star Wars", $"novo arquivo detectado e agrupado em Star Wars ({appeared?.Title})");
File.Delete(newFile);
await Task.Delay(1500);
Check(svc.FindByPath(newFile) == null, "arquivo apagado sai da biblioteca");

Console.WriteLine("== Edição manual ==");
var unk = movies.Single(m => m.Unidentified);
svc.UpdateMovieInfo(unk, "Harry Potter e a Ordem da Fênix", 2007, "teste");
Check(svc.CollectionOf(unk)?.Name == "Harry Potter" && !unk.Unidentified, "filme editado entra na coleção certa");
var mine = svc.CreateCollection("Meus Favoritos");
svc.SetMovieCollection(movies.First(m => m.Title.Contains("Matrix")), mine);
Check(svc.GetCollections().First(c => c.Id == mine.Id).Movies.Count == 1, "mover filme para coleção criada");
svc.RenameCollection(hp!, "Saga Harry Potter");
await svc.ScanAsync();
Check(svc.GetCollections().Any(c => c.Name == "Saga Harry Potter" && c.Movies.Count == 4), "renomear coleção persiste após reescanear");

Console.WriteLine("== Baixador ==");
var server = new TestServer(Path.Combine(root, "serve"));
int maxSeen = 0;
var dm = new DownloadManager(() => svc.Settings.MaxParallelDownloads);
svc.Settings.MaxParallelDownloads = 2;
var done = new List<Task>();
dm.Completed += it => done.Add(svc.EnqueueFile(it.FinalPath!, it.Title));
var dlFolder = svc.Settings.DownloadFolder!;
var input = string.Join("\n", new[]
{
    server.Url("/vauth/tok1/hp4.mp4") + " | Harry Potter e o Cálice de Fogo (2005)",
    "Star Wars: Episódio VI - O Retorno de Jedi (1983) | " + server.Url("/vauth/tok2/sw6.mp4"),
    server.Url("/vauth/abc123?file=generico"),
    server.Url("/vauth/expired/x.mp4"),
    server.Url("/vauth/flaky/2/hp4.mp4") + " Cálice Flaky",
    server.Url("/vauth/html/x"),
    server.Url("/vauth/tok1/hp4.mp4"), // repetido
});
var parsed = DownloadManager.ParseInput(input);
Check(parsed.Count == 7 && parsed[0].Title == "Harry Potter e o Cálice de Fogo (2005)" && parsed[1].Title!.StartsWith("Star Wars") && parsed[2].Title == null, "interpretação dos links colados");
var items = parsed.Select(p => dm.Add(p.Url, p.Title, dlFolder)).ToList();
Check(items[6] == null, "link repetido ignorado");
var watchTask = Task.Run(async () => { while (dm.HasActive) { maxSeen = Math.Max(maxSeen, dm.ActiveCount); await Task.Delay(20); } });
// adiciona mais enquanto baixa
var big = dm.Add(server.Url("/vauth/tok3/big.mp4?slow=1"), "Filme Grande Cancelado", dlFolder);
await Task.Delay(300);
var big2 = dm.Add(server.Url("/vauth/tok4/big.mp4"), null, dlFolder);
for (int i = 0; i < 100 && big!.Downloaded == 0; i++) await Task.Delay(100);
dm.Cancel(big!);
await watchTask;
await Task.WhenAll(done.ToArray());
foreach (var it in dm.Items) Console.WriteLine($"    [{it.StatusText,-10}] {it.DisplayName,-45} {it.SizeText,-22} {it.PercentText,-5} {it.ErrorMessage}");
Check(maxSeen <= 2 && maxSeen >= 1, $"limite de 2 downloads simultâneos respeitado (máx visto {maxSeen})");
Check(items[0]!.Status == DownloadStatus.Completed && items[0]!.FileName == "Harry Potter e o Cálice de Fogo (2005).mp4", "download com nome definido pelo usuário");
Check(items[2]!.Status == DownloadStatus.Completed && items[2]!.FileName.StartsWith("video_"), $"download sem nome usa nome provisório ({items[2]!.FileName})");
Check(items[3]!.Status == DownloadStatus.Error && items[3]!.ErrorMessage!.Contains("expirado"), "HTTP 403 avisa link expirado");
Check(items[4]!.Status == DownloadStatus.Completed && server.Hits["/vauth/flaky/2/hp4.mp4"] == 3, $"novas tentativas automáticas após queda (requisições: {server.Hits["/vauth/flaky/2/hp4.mp4"]})");
Check(items[5]!.Status == DownloadStatus.Error, "página HTML rejeitada");
Check(big!.Status == DownloadStatus.Canceled && !Directory.GetFiles(dlFolder, "*.part").Any(), "cancelar apaga arquivo incompleto");
Check(big2!.Status == DownloadStatus.Completed && new FileInfo(big2.FinalPath!).Length == new FileInfo(Path.Combine(root, "serve", "big.mp4")).Length, "arquivo grande baixado completo");
var hp4 = svc.FindByPath(items[0]!.FinalPath!);
Check(hp4 != null && hp4.Title == "Harry Potter e o Cálice de Fogo" && hp4.Year == 2005 && svc.CollectionOf(hp4)?.Name == "Saga Harry Potter", $"download entra na biblioteca já agrupado ({hp4?.Title} / {svc.CollectionOf(hp4!)?.Name})");
using (var tf = TagLib.File.Create(items[0]!.FinalPath!)) Check(tf.Tag.Title == "Harry Potter e o Cálice de Fogo" && tf.Tag.Year == 2005, "título gravado nos metadados do arquivo");
var sw6 = svc.FindByPath(items[1]!.FinalPath!);
Check(sw6 != null && svc.CollectionOf(sw6)?.Name == "Star Wars", "Star Wars VI baixado entra na coleção Star Wars");
var gen = svc.FindByPath(items[2]!.FinalPath!);
Check(gen != null && gen.Unidentified, "download genérico vai para Não identificados");
dm.Retry(items[3]!);
await Task.Delay(1500);
Check(items[3]!.Status == DownloadStatus.Error, "tentar de novo funciona (continua 403)");

Console.WriteLine("== Persistência ==");
var svc2 = new LibraryService(); svc2.Load();
Check(svc2.GetMovies().Count == svc.GetMovies().Count && svc2.GetCollections().Any(c => c.Name == "Meus Favoritos"), "biblioteca salva e recarregada");

Console.WriteLine();
Console.WriteLine($"RESULTADO: {passes} ok, {fails} falhas");
svc.StopWatching();
return fails == 0 ? 0 : 1;

static void CopyDir(string src, string dst)
{
    Directory.CreateDirectory(dst);
    foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
    foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
}
