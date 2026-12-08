using System.Text.RegularExpressions;

namespace Cinemateca.Core;

/// <summary>Base local de franquias conhecidas (funciona sem internet).</summary>
public static class FranchiseCatalog
{
    static readonly (string Name, string Pattern)[] Raw =
    {
        // MCU primeiro (Homem-Aranha do MCU entra aqui)
        ("Marvel", @"\bvingadores\b|\bavengers\b|homem de ferro|\biron man\b|capitao america|captain america|^thor\b|guardioes da galaxia|guardians of the galaxy|pantera negra|black panther|doutor estranho|doctor strange|homem formiga|ant man|capita marvel|captain marvel|viuva negra|black widow|shang chi|^eternos\b|^eternals\b|incrivel hulk|incredible hulk|de volta ao lar|homecoming|longe de casa|far from home|sem volta para casa|no way home|^thunderbolts|quarteto fantastico primeiros passos"),
        ("Star Wars", @"star wars|guerra nas estrelas|rogue one|^han solo|ameaca fantasma|phantom menace|ataque dos clones|attack of the clones|vinganca dos sith|revenge of the sith|uma nova esperanca|a new hope|imperio contra ataca|empire strikes back|retorno de jedi|return of the jedi|despertar da forca|force awakens|ultimos jedi|last jedi|ascensao skywalker|rise of skywalker"),
        ("Harry Potter", @"harry potter|pedra filosofal|camara secreta|prisioneiro de azkaban|calice de fogo|ordem da fenix|enigma do principe|reliquias da morte|sorcerer s stone|philosopher s stone|chamber of secrets|prisoner of azkaban|goblet of fire|order of the phoenix|half blood prince|deathly hallows"),
        ("Animais Fantásticos", @"animais fantasticos|fantastic beasts"),
        ("O Senhor dos Anéis", @"senhor dos aneis|lord of the rings|sociedade do anel|fellowship of the ring|as duas torres|the two towers|retorno do rei|return of the king"),
        ("O Hobbit", @"\bhobbit\b"),
        ("Velozes e Furiosos", @"velozes e furiosos|velozes furiosos|fast and furious|fast furious|^fast five|^fast x\b|^furious \d|^velozes\b|hobbs and shaw|hobbs e shaw|^2 fast|tokyo drift|desafio em toquio|mais velozes|^\+ velozes"),
        ("Matrix", @"\bmatrix\b"),
        ("Jurassic Park", @"jurassic|jurassico|parque dos dinossauros|mundo perdido jurassic"),
        ("Toy Story", @"toy story|^lightyear"),
        ("Shrek", @"\bshrek\b|gato de botas|puss in boots"),
        ("Piratas do Caribe", @"piratas do caribe|pirates of the caribbean"),
        ("Missão: Impossível", @"missao impossivel|mission impossible"),
        ("Jogos Vorazes", @"jogos vorazes|hunger games|catching fire|mockingjay"),
        ("A Saga Crepúsculo", @"crepusculo|twilight"),
        ("Transformers", @"transformers|^bumblebee"),
        ("Rocky / Creed", @"^rocky\b|^creed\b"),
        ("O Exterminador do Futuro", @"exterminador do futuro|terminator"),
        ("De Volta para o Futuro", @"de volta para o futuro|back to the future"),
        ("Indiana Jones", @"indiana jones|cacadores da arca perdida|raiders of the lost ark"),
        ("Alien", @"^aliens?\b|^prometheus\b|^alien romulus"),
        ("Duro de Matar", @"duro de matar|die hard"),
        ("John Wick", @"john wick"),
        ("Homem-Aranha", @"homem aranha|spider man|aranhaverso|spider verse"),
        ("Batman", @"batman|cavaleiro das trevas|dark knight"),
        ("X-Men", @"x men|wolverine|^logan\b"),
        ("Deadpool", @"deadpool"),
        ("Carros", @"^carros\b|^cars\b"),
        ("Procurando Nemo", @"procurando nemo|procurando dory|finding nemo|finding dory"),
        ("Meu Malvado Favorito", @"meu malvado favorito|despicable me|^minions\b"),
        ("Madagascar", @"madagascar|pinguins de madagascar"),
        ("A Era do Gelo", @"era do gelo|ice age"),
        ("Kung Fu Panda", @"kung fu panda"),
        ("Como Treinar o Seu Dragão", @"como treinar o seu dragao|how to train your dragon"),
        ("Frozen", @"^frozen\b"),
        ("Os Incríveis", @"^os incriveis|^the incredibles|^incredibles"),
        ("Jogos Mortais", @"jogos mortais|^saw\b"),
        ("Invocação do Mal", @"invocacao do mal|the conjuring|annabelle|^a freira|^the nun\b"),
        ("Premonição", @"premonicao|final destination"),
        ("Bourne", @"\bbourne\b"),
        ("007 – James Bond", @"^007|james bond|cassino royale|casino royale|quantum of solace|skyfall|^spectre|sem tempo para morrer|no time to die|goldfinger|^o amanha nunca morre|tomorrow never dies|goldeneye"),
        ("Planeta dos Macacos", @"planeta dos macacos|planet of the apes"),
        ("Karatê Kid", @"karate kid"),
        ("Esqueceram de Mim", @"esqueceram de mim|home alone"),
        ("Uma Noite no Museu", @"noite no museu|night at the museum"),
        ("Pânico", @"^panico\b|^scream\b"),
        ("Halloween", @"^halloween\b"),
        ("Sexta-Feira 13", @"sexta feira 13|friday the 13th"),
        ("A Hora do Pesadelo", @"hora do pesadelo|nightmare on elm street"),
        ("Mad Max", @"mad max|^furiosa\b"),
        ("Predador", @"^predador|^predator|^the predator|^o predador"),
        ("O Poderoso Chefão", @"poderoso chefao|godfather"),
        ("Star Trek", @"star trek|jornada nas estrelas"),
        ("Divergente", @"^divergente|^divergent|^insurgente|^insurgent|^convergente|^allegiant"),
        ("Maze Runner", @"maze runner"),
        ("Os Mercenários", @"os mercenarios|the expendables|^expendables"),
        ("Tropa de Elite", @"tropa de elite"),
        ("Se Beber, Não Case!", @"se beber nao case|the hangover|^hangover"),
        ("American Pie", @"american pie"),
        ("Todo Mundo em Pânico", @"todo mundo em panico|scary movie"),
        ("Gente Grande", @"gente grande|grown ups"),
        ("Sherlock Holmes", @"sherlock holmes"),
        ("Truque de Mestre", @"truque de mestre|now you see me"),
        ("MonsterVerse", @"godzilla|\bkong\b"),
        ("Monstros S.A.", @"monstros s ?a\b|universidade monstros|monsters inc|monsters university"),
        ("Hotel Transilvânia", @"hotel transilvania|hotel transylvania"),
        ("Homens de Preto", @"homens de preto|men in black|^mib\b"),
        ("Bad Boys", @"^bad boys"),
        ("A Hora do Rush", @"hora do rush|rush hour"),
        ("Rambo", @"\brambo\b"),
        ("Avatar", @"^avatar\b"),
        ("Duna", @"^duna\b|^dune\b"),
        ("Kill Bill", @"kill bill"),
        ("Superman", @"superman|homem de aco|man of steel"),
        ("Mulher-Maravilha", @"mulher maravilha|wonder woman"),
        ("Coringa", @"^coringa\b|^joker\b"),
        ("Jumanji", @"jumanji"),
        ("Caça-Fantasmas", @"caca fantasmas|ghostbusters"),
        ("Os Smurfs", @"smurfs"),
        ("Rio", @"^rio( \d)?$"),
        ("Ace Ventura", @"ace ventura"),
        ("Bad Boys", @"^bad boys"),
        ("Moana", @"^moana\b"),
        ("Divertida Mente", @"divertida mente|inside out"),
        ("Zootopia", @"^zootopia"),
        ("Sonic", @"^sonic\b"),
        ("Velocidade Máxima", @"velocidade maxima|^speed\b"),
        ("Atividade Paranormal", @"atividade paranormal|paranormal activity"),
        ("Busca Implacável", @"busca implacavel|^taken\b"),
        ("Rei Leão", @"rei leao|lion king|^mufasa"),
        ("Bob Esponja", @"bob esponja|spongebob"),
        ("Pokémon", @"pokemon"),
        ("Dragon Ball", @"dragon ball"),
        ("Naruto", @"^naruto|^boruto"),
        ("Tartarugas Ninja", @"tartarugas ninja|ninja turtles"),
        ("Kingsman", @"kingsman"),
        ("Equalizador", @"^o protetor|^equalizer|^the equalizer|^o equalizador"),
        ("Esquadrão Suicida", @"esquadrao suicida|suicide squad"),
        ("Venom", @"^venom\b"),
        ("Hellboy", @"hellboy"),
        ("Resident Evil", @"resident evil"),
        ("Anjos da Lei", @"anjos da lei|jump street"),
        ("Gremlins", @"gremlins"),
        ("Chucky – Brinquedo Assassino", @"brinquedo assassino|child s play|chucky"),
        ("Quarteto Fantástico", @"quarteto fantastico|fantastic four"),
    };

    static readonly List<(string Name, Regex Rx)> Entries = Raw
        .GroupBy(r => r.Name).Select(g => g.First())
        .Select(r => (r.Name, new Regex(r.Pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant))).ToList();

    public static string? Match(params string?[] texts)
    {
        foreach (var t in texts)
        {
            if (string.IsNullOrWhiteSpace(t)) continue;
            var n = TextUtil.Normalize(t);
            foreach (var (name, rx) in Entries)
                if (rx.IsMatch(n)) return name;
        }
        return null;
    }

    public static IEnumerable<string> Names => Entries.Select(e => e.Name);
}
