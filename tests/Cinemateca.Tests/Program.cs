using Cinemateca.Core;
using Cinemateca.Tests;

if (args.Length > 0 && args[0] == "serve")
{
    var srv = new TestServer(args[1], int.Parse(args[2]));
    Console.WriteLine($"Servidor em http://127.0.0.1:{srv.Port}/vauth/...");
    await Task.Delay(-1);
}

if (args.Length > 0 && args[0] == "fakeapi")
{
    var fa = new FakeApi(File.ReadAllBytes(args[1]));
    Console.WriteLine(fa.Base);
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
for (int i = 0; i < 40 && svc.FindByPath(newFile) != null; i++) await Task.Delay(500);
Check(svc.FindByPath(newFile) == null, "arquivo apagado (por fora) sai da biblioteca depois da carência");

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
Check(Sha(items[0]!.FinalPath!) == Sha(Path.Combine(root, "serve", "hp4.mp4")), "download sai idêntico ao do servidor (nada gravado no arquivo)");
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

svc.StopWatching();

Console.WriteLine("== Separação pelos metadados do MP4 ==");
var work3 = Path.Combine(work, "meta");
var lib3 = Path.Combine(work3, "Filmes");
CopyDir(Path.Combine(root, "Meta"), lib3);
// tag personalizada ----:com.apple.iTunes:collection
var custom = Path.Combine(lib3, "custom_x.mp4");
File.Copy(Path.Combine(lib3, "clip_e.mp4"), custom);
using (var tf = TagLib.File.Create(custom))
{
    var ap = (TagLib.Mpeg4.AppleTag)tf.GetTag(TagLib.TagTypes.Apple, true);
    ap.Title = "Missão Lunar"; ap.Album = null;
    ap.SetDashBox("com.apple.iTunes", "collection", "Trilogia Lunar");
    tf.Save();
}
AppPaths.Init(Path.Combine(work3, "data"));
var s3 = new LibraryService(); s3.Load(); s3.Settings.LibraryFolders.Add(lib3);
await s3.ScanAsync();
s3.StartWatching();
void Dump3()
{
    foreach (var m in s3.GetMovies().OrderBy(m => m.FilePath))
        Console.WriteLine($"    - {Path.GetRelativePath(lib3, m.FilePath),-40} '{m.Title}' {m.Year} seq={m.SequenceNumber} meta={m.MetaCollection}{(m.MetaCollectionIsAlbum ? "(álbum)" : "")} gen={m.Genre} col={s3.CollectionOf(m)?.Name ?? "-"}");
}
Dump3();
var cols3 = s3.GetCollections();
var fronteira = cols3.FirstOrDefault(c => c.Name == "Saga Fronteira");
Check(fronteira?.Movies.Select(m => m.Title).SequenceEqual(new[] { "Operação Fronteira", "Retorno ao Deserto", "O Último Posto" }) == true, "álbum em comum separa títulos sem relação, em ordem (inclui subpasta)");
Check(fronteira?.Movies[0].Genre == "Ação" && fronteira.Movies[0].Year == 2010, "gênero e ano lidos dos metadados");
var aurora = cols3.FirstOrDefault(c => c.Name == "Crônicas de Aurora");
Check(aurora?.Movies.Count == 3 && aurora.Movies[0].Title == "A Origem" && aurora.Movies[1].Title == "O Despertar",
    $"série (tvsh) ordenada por episódio + arquivo sem tag entra pelo título ({string.Join(", ", aurora?.Movies.Select(m => m.Title) ?? [])})");
Check(cols3.Any(c => c.Name == "Clássicos de Domingo" && c.Movies.Count == 1), "agrupamento (©grp) explícito cria coleção");
Check(cols3.Any(c => c.Name == "Trilogia Lunar" && c.Movies.Count == 1), "tag personalizada 'collection' cria coleção");
Check(s3.GetMovies().Where(m => m.Title is "Filme Sozinho" or "Outro Sozinho").All(m => m.CollectionId == null), "álbum igual ao título / álbum único não criam coleção");
Check(s3.GetMovies().Count == 10, $"10 filmes (tem {s3.GetMovies().Count})");

// o app nunca mexe nos arquivos: nada movido, nada alterado
var snap3 = Snapshot(lib3);
await s3.RereadAllAsync();
await Task.Delay(2000);
Check(SameSnapshot(snap3, Snapshot(lib3)), "reler/separar coleções não altera nem move nenhum arquivo");

// biblioteca antiga (sem leitura de coleção) é relida automaticamente
foreach (var m in s3.GetMovies()) { m.MetaVersion = 0; m.MetaCollection = null; m.CollectionId = null; }
lock (s3.Sync) CollectionBuilder.Rebuild(s3.Data);
await s3.ScanAsync();
Check(s3.GetCollections().FirstOrDefault(c => c.Name == "Saga Fronteira")?.Movies.Count == 3, "biblioteca antiga relida e separada ao reescanear");
s3.StopWatching();

Console.WriteLine("== Identificação automática (TMDB + IA, servidores simulados) ==");
var api = new FakeApi(File.ReadAllBytes(Path.Combine(root, "cover.jpg")));
TmdbClient.ApiBase = api.Base + "/3";
TmdbClient.ImageBase = api.Base + "/t/p/";
var work4 = Path.Combine(work, "ident");
var lib4 = Path.Combine(work4, "Filmes");
var plain = Path.Combine(root, "serve", "generico.mp4");
void Put(string rel) { var p = Path.Combine(lib4, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.Copy(plain, p); }
Put("Matrix (1999).mp4");
Put("Shrek 2.mp4");
Put(@"Disney anos 90\O Rei Leao.mp4");
Put("hp.pdf.2001.1080p.WEB-DL.mp4");
Put(@"Harry Potter e a Camara Secreta (2002)\VID_0001.mp4");
Put("VID_20260101_120000.mp4");
AppPaths.Init(Path.Combine(work4, "data")); AiClient.ResetCache();
var s4 = new LibraryService(); s4.Load();
s4.Settings.LibraryFolders.Add(lib4);
s4.Settings.TmdbApiKey = "chave-tmdb-de-teste";
await s4.ScanAsync();
void Dump4()
{
    foreach (var m in s4.GetMovies().OrderBy(m => m.FilePath))
        Console.WriteLine($"    - {Path.GetRelativePath(lib4, m.FilePath),-48} '{m.Title}' {m.Year} tmdb={m.TmdbId} via={m.IdentifyMethod} revisar={m.NeedsReview} nãoid={m.Unidentified} col={s4.CollectionOf(m)?.Name ?? "-"}");
}
Dump4();
Movie M4(string rel) => s4.FindByPath(Path.Combine(lib4, rel))!;
var matrix = M4("Matrix (1999).mp4");
Check(matrix.TmdbId == 603 && matrix.Title == "Matrix" && matrix.Year == 1999 && matrix.IdentifyMethod == "tmdb", "nome limpo identificado sozinho no TMDB");
Check(matrix.Genre == "Ação, Ficção científica" && matrix.Synopsis == "Sinopse de Matrix" && matrix.PosterPath != null && File.Exists(matrix.PosterPath), "gênero, sinopse e pôster do TMDB");
Check(api.SearchCalls > 0, "TMDB respondeu 429 uma vez e o app tentou de novo");
Check(Sha(matrix.FilePath) == Sha(plain), "identificar pelo TMDB não altera o MP4 (mesmo hash)");
Check(M4("Shrek 2.mp4").TmdbId == 809, "\"Shrek 2\" não é confundido com \"Shrek\"");
var leao = M4(@"Disney anos 90\O Rei Leao.mp4");
Check(leao.TmdbId == null && leao.NeedsReview && leao.Title == "O Rei Leao", "dois filmes iguais (1994/2019) sem IA: fica para conferir, nada inventado");
var hpMessy = M4("hp.pdf.2001.1080p.WEB-DL.mp4");
Check(hpMessy.TmdbId == null, "nome bagunçado sem IA não é identificado");
var hpOrigTitle = hpMessy.Title; var hpOrigYear = hpMessy.Year;
Check(M4(@"Harry Potter e a Camara Secreta (2002)\VID_0001.mp4").TmdbId == 672, "arquivo genérico identificado pelo nome da pasta");
Check(M4("VID_20260101_120000.mp4").Unidentified, "arquivo genérico sem pasta útil continua em Não identificados");
int searchesBefore = api.SearchCalls;
Check(await s4.ScanAsync() == 0 && api.SearchCalls == searchesBefore, "reescanear não busca de novo nem reprocessa");

// liga a IA
var ai = new AiClient(api.Base + "/v1", "chave-errada", "modelo-free");
Check((await ai.TestAsync())?.Contains("recusada") == true, "IA com chave errada avisa");
Check(await new AiClient(api.Base + "/v1", api.ValidAiKey, "modelo-free").TestAsync() == null, "teste da IA ok");
Check((await ai.ListModelsAsync()).FirstOrDefault() is { Id: "modelo-free", Free: true }, "lista de modelos da IA (gratuitos primeiro)");
s4.Settings.AiEnabled = true; s4.Settings.AiBaseUrl = api.Base + "/v1"; s4.Settings.AiApiKey = api.ValidAiKey; s4.Settings.AiModel = "modelo-free";
await s4.EnrichAllAsync(onlyMissing: true);
Dump4();
Check(hpMessy.TmdbId == 671 && hpMessy.Title == "Harry Potter e a Pedra Filosofal" && hpMessy.IdentifyMethod == "ia+tmdb", "IA interpretou o nome bagunçado e o TMDB confirmou");
Check(leao.TmdbId == 8587 && leao.Year == 1994 && leao.IdentifyMethod == "ia-escolha" && !leao.NeedsReview, "IA desempatou O Rei Leão (1994) pela pasta");
Check(!api.AiPrompts.Any(p => p.Contains("VID_20260101")), "IA não é consultada para nome 100% genérico (não chuta)");
var hpCol = s4.GetCollections().FirstOrDefault(c => c.Movies.Any(m => m.TmdbId == 671));
Check(hpCol?.Movies.Select(m => m.TmdbId).SequenceEqual(new int?[] { 671, 672 }) == true, $"os dois Harry Potter na mesma coleção, em ordem ({hpCol?.Name})");
int aiBefore = api.AiCalls;
hpMessy.TmdbId = null; hpMessy.TmdbChecked = false; hpMessy.Title = hpOrigTitle; hpMessy.Year = hpOrigYear; hpMessy.TitleSource = "filename";
await s4.EnrichFromTmdbAsync(hpMessy);
Check(api.AiCalls == aiBefore && hpMessy.TmdbId == 671, "respostas da IA ficam em cache (não gasta o limite de novo)");

// escolha manual na janela "Identificar"
var cands = await s4.SearchTmdbAsync("O Rei Leão", null);
Check(cands.Count == 2, "busca manual mostra os candidatos");
Check(await s4.IdentifyManuallyAsync(leao, 420818) && leao.Year == 2019 && leao.TmdbLocked && leao.IdentifyMethod == "manual", "escolha manual aplicada");
await s4.EnrichAllAsync(onlyMissing: false);
Check(leao.TmdbId == 420818, "identificar todos de novo não desfaz a escolha manual");
Check(Sha(leao.FilePath) == Sha(plain), "escolha manual fica só no banco do app (arquivo intacto)");
var s4b = new LibraryService(); s4b.Load();
Check(s4b.FindByPath(leao.FilePath)?.TmdbId == 420818, "escolha manual persistida no banco do app");
Check(Snapshot(lib4).Keys.All(k => !k.Contains(".tmp")) && SnapshotAll(lib4, s4), "nenhum arquivo da biblioteca alterado depois de TMDB, capas e miniaturas");

// outro computador, sem chave do TMDB: a identificação vem do próprio arquivo
var work5 = Path.Combine(work, "outro_pc");
Directory.CreateDirectory(Path.Combine(work5, "Filmes"));
Ffmpeg("-i", plain, "-c", "copy", "-metadata", "title=Matrix", "-metadata", "date=1999", "-metadata", "comment=Matrix #1 - TMDB 603", Path.Combine(work5, "Filmes", "qualquer_nome.mp4"));
AppPaths.Init(Path.Combine(work5, "data")); AiClient.ResetCache();
var s5 = new LibraryService(); s5.Load(); s5.Settings.LibraryFolders.Add(Path.Combine(work5, "Filmes"));
await s5.ScanAsync();
var mx = s5.GetMovies().Single();
Check(mx.Title == "Matrix" && mx.Year == 1999 && mx.TmdbId == 603, $"arquivo com ©cmt \"TMDB 603\" identificado sem internet ({mx.Title} {mx.Year} {mx.TmdbId})");

// ---------------------------------------------------------------------------------------------
Console.WriteLine("== Somente leitura: metadados padrão (ilst) e substituição feita pelo ffmpeg ==");
var work6 = Path.Combine(work, "readonly");
var lib6 = Path.Combine(work6, "Filmes");
Directory.CreateDirectory(lib6);
string F6(string n) => Path.Combine(lib6, n);
Ffmpeg("-i", plain, "-c", "copy", "-metadata", "title=Harry Potter e a Câmara Secreta", "-metadata", "date=2002", "-metadata", "genre=Fantasia",
       "-metadata", "album=Harry Potter", "-metadata", "track=2", "-metadata", "comment=Harry Potter #2 - TMDB 672", F6("2 - HP Camara 4K.mp4"));
Ffmpeg("-i", plain, "-c", "copy", "-metadata", "title=Harry Potter e a Pedra Filosofal", "-metadata", "date=2001",
       "-metadata", "album=Harry Potter", "-metadata", "track=1", "-metadata", "comment=Harry Potter #1 - TMDB 671", F6("1 - HP Pedra 4K.mp4"));
Ffmpeg("-i", plain, "-c", "copy", "-metadata", "title=Han Solo: Uma História Star Wars", "-metadata", "date=2018",
       "-metadata", "comment=Star Wars (Spin-off) - TMDB 348350", F6("Han Solo - Uma História Star Wars (2018).mp4"));
var before6 = Snapshot(lib6);
AppPaths.Init(Path.Combine(work6, "data")); AiClient.ResetCache();
var s6 = new LibraryService(); s6.Load(); s6.Settings.LibraryFolders.Add(lib6); s6.Settings.TmdbApiKey = "chave-tmdb-de-teste";
await s6.ScanAsync();
s6.StartWatching();
await s6.EnrichAllAsync();
void Dump6() { foreach (var m in s6.GetMovies().OrderBy(m => m.FilePath)) Console.WriteLine($"    - {Path.GetFileName(m.FilePath),-46} '{m.Title}' {m.Year} seq={m.SequenceNumber} tmdb={m.TmdbId} gen={m.Genre} col={s6.CollectionOf(m)?.Name ?? "-"}"); }
Dump6();
var ro2 = s6.FindByPath(F6("2 - HP Camara 4K.mp4"));
var ro1 = s6.FindByPath(F6("1 - HP Pedra 4K.mp4"));
var han = s6.FindByPath(F6("Han Solo - Uma História Star Wars (2018).mp4"));
Check(ro2 is { Title: "Harry Potter e a Câmara Secreta", Year: 2002, TmdbId: 672, SequenceNumber: 2 }, "©nam, ©day, trkn e TMDB do ©cmt lidos");
Check(ro1?.TmdbId == 671 && ro1.SequenceNumber == 1, "segundo filme da saga lido");
var hpc6 = s6.CollectionOf(ro1!);
Check(hpc6 != null && hpc6.Movies.Select(m => m.TmdbId).SequenceEqual(new int?[] { 671, 672 }), $"saga montada pelo álbum, em ordem pela faixa ({hpc6?.Name})");
Check(han?.TmdbId == 348350 && han.Year == 2018, "spin-off: TMDB lido de \"Saga (Spin-off) - TMDB N\"");
Check(ro2!.Synopsis == null || !ro2.Synopsis.Contains("TMDB"), "comentário de id não vira sinopse");
Check(SameSnapshot(before6, Snapshot(lib6)), "depois de escanear, TMDB, capas e miniaturas: todos os arquivos idênticos (hash, tamanho e data)");
Check(Directory.GetFiles(lib6).All(Probe), "todos continuam abrindo no ffprobe");

// enquanto o app lê, outro programa ainda pode renomear o arquivo (FileShare.Delete)
using (var h = SharedFile.OpenRead(F6("1 - HP Pedra 4K.mp4")))
{
    bool okRen; try { File.Move(F6("1 - HP Pedra 4K.mp4"), F6("ren.bak")); File.Move(F6("ren.bak"), F6("1 - HP Pedra 4K.mp4")); okRen = true; } catch { okRen = false; }
    Check(okRen, "arquivo aberto pelo app pode ser renomeado por outro programa");
}
var md6 = await MetadataReader.ReadAsync(F6("2 - HP Camara 4K.mp4"));
bool okRep2; try { var t = F6("y.tmp.mp4"); File.Copy(F6("2 - HP Camara 4K.mp4"), t); File.Move(t, F6("2 - HP Camara 4K.mp4"), true); okRep2 = true; } catch { okRep2 = false; }
Check(okRep2 && md6.TmdbId == 672, "logo após a leitura dos metadados o arquivo não fica travado");

// ffmpeg regrava com o app aberto: cópia .tmp.mp4 + substituição
await Task.Delay(3000);
var target = F6("2 - HP Camara 4K.mp4");
var tmp6 = F6("2 - HP Camara 4K.tmp.mp4");
Ffmpeg("-i", target, "-c", "copy", "-map_metadata", "0", "-metadata", "title=Harry Potter e a Câmara Secreta (Remux)", tmp6);
await Task.Delay(1500); // o observador vê o .tmp.mp4 sendo criado
File.Move(tmp6, target, true);
// variação: apaga e renomeia (outros programas fazem assim)
var target2 = F6("Han Solo - Uma História Star Wars (2018).mp4");
var tmp7 = F6("Han Solo - Uma História Star Wars (2018).mp4.part");
Ffmpeg("-i", target2, "-c", "copy", "-map_metadata", "0", "-f", "mp4", tmp7);
File.Delete(target2); await Task.Delay(300); File.Move(tmp7, target2);
Movie? remux = null;
var newWrite = new FileInfo(target).LastWriteTimeUtc;
for (int i = 0; i < 60; i++) { await Task.Delay(500); remux = s6.FindByPath(target); if (remux?.FileModifiedUtc == newWrite) break; }
await Task.Delay(12000); // passa da carência de remoção
Dump6();
Check(File.Exists(target) && File.Exists(target2) && File.Exists(F6("1 - HP Pedra 4K.mp4")), "nenhum arquivo sumiu depois das substituições");
Check(!Directory.GetFiles(lib6).Any(f => f.Contains(".tmp") || f.EndsWith(".part")), "temporários do ffmpeg não ficaram para trás");
Check(remux != null && remux.FileModifiedUtc == newWrite && remux.FileSize == new FileInfo(target).Length && remux.TmdbId == 672, "biblioteca releu o arquivo regravado e manteve a identificação");
Check(s6.GetMovies().Count == 3 && s6.GetMovies().All(m => !m.FilePath.Contains(".tmp")), $"temporário nunca entrou na biblioteca e nada foi removido ({s6.GetMovies().Count} filmes)");
Check(s6.FindByPath(target2)?.TmdbId == 348350, "arquivo apagado+renomeado manteve o registro (TMDB)");
Check(Directory.GetFiles(lib6).All(Probe), "todos continuam abrindo no ffprobe após a substituição");
s6.StopWatching();

// JSON de IA com texto em volta
Check(AiClient.Json("Aqui está:\n```json\n{\"a\": \"x}\", \"b\": 2}\n``` fim")?.GetProperty("b").GetInt32() == 2, "lê JSON da IA mesmo com texto em volta");

Console.WriteLine();
Console.WriteLine($"RESULTADO: {passes} ok, {fails} falhas");
return fails == 0 ? 0 : 1;

static string Sha(string path)
{
    using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs));
}
static Dictionary<string, string> Snapshot(string dir) =>
    Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Where(f => !f.Contains(Path.DirectorySeparatorChar + "data" + Path.DirectorySeparatorChar))
        .ToDictionary(f => f, f => { var fi = new FileInfo(f); return $"{Sha(f)}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"; }, StringComparer.OrdinalIgnoreCase);
static bool SameSnapshot(Dictionary<string, string> a, Dictionary<string, string> b) =>
    a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
static bool SnapshotAll(string dir, LibraryService s) => s.GetMovies().All(m => File.Exists(m.FilePath));
static void Ffmpeg(params string[] a)
{
    var psi = new System.Diagnostics.ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
    foreach (var x in new[] { "-loglevel", "error", "-y" }.Concat(a)) psi.ArgumentList.Add(x);
    using var p = System.Diagnostics.Process.Start(psi)!; var err = p.StandardError.ReadToEnd(); p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception("ffmpeg: " + err);
}
static bool Probe(string f)
{
    var psi = new System.Diagnostics.ProcessStartInfo("ffprobe") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var x in new[] { "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", f }) psi.ArgumentList.Add(x);
    using var p = System.Diagnostics.Process.Start(psi)!; var o = p.StandardOutput.ReadToEnd(); var e = p.StandardError.ReadToEnd(); p.WaitForExit();
    if (p.ExitCode != 0 || e.Length > 0) Console.WriteLine($"    ffprobe {Path.GetFileName(f)}: {e.Trim()}");
    return p.ExitCode == 0 && e.Length == 0;
}

static void CopyDir(string src, string dst)
{
    Directory.CreateDirectory(dst);
    foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)));
    foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
}
