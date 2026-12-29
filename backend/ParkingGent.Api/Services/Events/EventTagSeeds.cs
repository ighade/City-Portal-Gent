namespace ParkingGent.Api.Services.Events;

/// <summary>
/// Een tag uit het vocabulaire met zijn betekenis en een patroon (NL/FR/EN) dat in de tekst moet staan voor het
/// model de tag mag geven. Het patroon is ook een alias bij zoeken: "r&amp;b" en "hip hop" vinden hun tag zonder model.
/// </summary>
public sealed record TagSeed(string Tag, string Group, string Description, string Pattern);

/// <summary>
/// De genres en onderwerpen die bovenop de algemene tags van <see cref="EventTags.Ai"/> komen. Ze staan in de database
/// met een vector (<c>EventTagDefinitions</c>); de tagger krijgt per evenement alleen de dichtstbijzijnde, zodat de lijst
/// kort blijft hoe groot het vocabulaire ook wordt.
/// </summary>
public static class EventTagSeeds
{
    public const string Genre = "genre";
    public const string Topic = "topic";

    public static readonly IReadOnlyList<TagSeed> All =
    [
        // Muziekgenres: elk impliceert "music".
        new("techno", Genre, "techno music: a techno night, techno DJ set or techno club event", @"techno"),
        new("tekno", Genre, "tekno, hardtek or free-party style rave with hard, repetitive electronic music", @"\btekno\b|\btekkno\b|hard-?tek\w*|free[ -]?party|teknival"),
        new("hardstyle", Genre, "hardstyle, hardcore, gabber or rawstyle hard dance", @"hardstyle|rawstyle|gabber|\bhardcore\b"),
        new("bounce", Genre, "bounce: the fast, bouncy hard-dance party style", @"\bbounce\b"),
        new("house", Genre, "house music: deep, tech, progressive or afro house, or a house DJ night", @"\b(?:deep|tech|progressive|acid|afro|future|funky|soulful)[ -]?house\b|\bhouse[ -]?(?:music|muziek|dj|set|night|party|feest)\b"),
        new("drum-and-bass", Genre, "drum and bass, jungle or breakbeat", @"drum ?(?:&|and|n|'n') ?bass|\bd&b\b|\bdnb\b|\bjungle\b|breakbeat"),
        new("trance", Genre, "trance, psytrance or goa", @"\btrance\b|psytrance|\bgoa\b"),
        new("electronic", Genre, "electronic music in general: electro, synth music or an EDM night", @"electro\w*|\bsynth\w*|\bedm\b|elektronisch\w*|electronic"),
        new("disco-funk", Genre, "disco, funk or soul grooves", @"\bdisco\b|\bfunk\w*|\bsoul\b|motown"),
        new("hip-hop", Genre, "hip hop, rap, trap or drill", @"hip[ -]?hop|\brap\b|\brapper\w*|\btrap\b|\bdrill\b|boom ?bap"),
        new("r-and-b", Genre, "R&B, rhythm and blues or neo-soul", @"\br ?(?:&|n|and|'n') ?b\b|\brnb\b|rhythm and blues|neo[ -]?soul"),
        new("afro", Genre, "afro music: afrobeats, amapiano, highlife or afro house", @"afro\w*|amapiano|highlife"),
        new("reggae", Genre, "reggae, dub, ska or dancehall", @"reggae|\bdub\b|\bska\b|dancehall"),
        new("latin", Genre, "latin music and dance: salsa, bachata, reggaeton, cumbia or kizomba", @"latin\w*|salsa|bachata|reggaeton|merengue|cumbia|kizomba"),
        new("jazz", Genre, "jazz, swing or bebop", @"\bjazz\w*|\bswing\b|bebop"),
        new("blues", Genre, "blues music", @"\bblues\b"),
        new("rock", Genre, "rock music or grunge", @"\brock\w*|grunge"),
        new("punk", Genre, "punk or hardcore punk", @"\bpunk\w*"),
        new("metal", Genre, "metal: heavy, death, black, doom or thrash metal", @"\bmetal\b|\bdoom\b|thrash"),
        new("indie", Genre, "indie, alternative, shoegaze or post-rock", @"\bindie\b|alternatieve? (?:rock|muziek)|alternative (?:rock|music)|shoegaze|post-?rock"),
        new("pop", Genre, "pop music, including K-pop and synthpop", @"\bpop\b(?![ -]?up)|k-?pop|synthpop"),
        new("folk", Genre, "folk, acoustic or singer-songwriter music", @"\bfolk\w*|singer[ -]?songwriter|akoestisch\w*|acoustic"),
        new("classical", Genre, "classical music: orchestra, chamber music, string quartet or symphony", @"klassiek\w*|classical|symphon\w+|symfon\w+|orkest|orchestra|kamermuziek|chamber music|strijkkwartet|string quartet"),
        new("opera", Genre, "opera or operetta", @"\bopera\b|operette"),
        new("world-music", Genre, "world music: flamenco, fado, balkan, klezmer or traditional music from elsewhere", @"world music|wereldmuziek|\bfado\b|flamenco|balkan|klezmer"),
        new("schlager", Genre, "schlager, folk-pop party music, levenslied or carnival music", @"schlager|levenslied|smartlap|carnaval|carnival"),

        // Onderwerpen en hobby's.
        new("pokemon", Topic, "Pokémon: trading cards, video games, tournaments, trading or merchandise", @"pok[eé]mon|pikachu|\bptcg\b"),
        new("card-games", Topic, "card games: trading card games (Pokémon, Magic: The Gathering, Yu-Gi-Oh, Lorcana), poker or other card games", @"kaartspel\w*|card ?games?|trading card\w*|\btcg\b|\bccg\b|magic[: ,]+the gathering|\bmtg\b|yu-?gi-?oh|lorcana|flesh and blood|pok[eé]mon[ -](?:kaart\w*|card\w*)|\bpoker\b|\bbridge\b|\bbelote\b|jeux de cartes"),
        new("video-games", Topic, "video games, esports, gaming tournaments or LAN parties", @"video ?games?|\bgaming\b|e-?sports?|\bgamers?\b|playstation|nintendo|lan[ -]?party|speedrun\w*|\bconsoles?\b"),
        new("tabletop", Topic, "board games, role-playing games (Dungeons & Dragons) and miniature wargames", @"board ?games?|bordspel\w*|jeux de soci[eé]t[eé]|dungeons|\bd&d\b|rollenspel\w*|role[ -]?playing|warhammer|miniatur\w*|wargam\w*"),
        new("anime-manga", Topic, "anime, manga, cosplay or Japanese pop culture", @"\banime\b|\bmanga\b|cosplay|otaku|japan\w* (?:pop|cultuur|culture)"),
        new("comics", Topic, "comics, graphic novels or a comic book fair", @"\bstrips?\b|\bcomics?\b|stripverhaal|stripbeurs|graphic novel|\bbd\b"),
        new("collectibles", Topic, "collectors' fairs and swaps: stickers, toys, cards, records, vintage items", @"verzamel\w*|collect\w*|ruilbeurs|swap ?meet|speelgoedbeurs|stickers?"),
        new("vinyl", Topic, "vinyl records, record fairs and record stores", @"vinyl|platenbeurs|platenwinkel|record (?:fair|store|shop)|\blps?\b"),
        new("photography", Topic, "photography and photo exhibitions", @"fotograf\w*|photograph\w*|foto-?tentoonstelling|photo exhibit\w*"),
        new("literature", Topic, "books, authors, readings, poetry and poetry slams", @"\bboek\w*|\bbooks?\b|literatu\w*|\bauteur|schrijver|author|poëzie|poezie|poetry|voordracht|readings?|lezing"),
        new("language-exchange", Topic, "language cafés, language exchange or conversation groups", @"taalcaf[eé]|taal ?uitwisseling|language (?:exchange|caf[eé])|conversation (?:table|group)|polyglot|conversation en langue"),
        new("dance", Topic, "dancing: social dance, dance classes, ballet or a dance performance", @"\bdans\w*|\bdanc\w*|ballroom|\btango\b|\bballet\b|\bdanse\b"),
        new("cooking", Topic, "cooking classes, chefs and culinary events", @"\bkook\w*|\bcooking\b|culinair\w*|culinary|\bchef\b|\bchefs\b|cuisine"),
        new("beer", Topic, "beer: tastings, breweries, craft beer or a beer festival", @"\bbier\w*|\bbeer\w*|brouwerij|brewery|brasserie|craft beer"),
        new("wine", Topic, "wine tastings, wine bars or wine festivals", @"\bwijn\w*|\bwine\w*|\bvin\b|\bvins\b|wijnproeverij"),
        new("vegan", Topic, "vegan, vegetarian or plant-based food", @"vegan\w*|vegetarisch\w*|vegetarian|veggie|plant[ -]?based"),
        new("family-friendly", Topic, "made for children or families", @"kinderen|\bkids?\b|\bkind\b|children|familie\w*|family|gezin\w*|enfants|kinder\w*"),
        new("seniors", Topic, "aimed at seniors or older people", @"senior\w*|\b5[05]\s?\+|ouderen|elderly|gepensioneerd\w*|retired"),
        new("lgbtq", Topic, "LGBTQ+ events, pride, queer nights or drag", @"lgbt\w*|\bqueer\b|\bpride\b|\bgay\b|\bdrag\b|holebi\w*"),
        new("students", Topic, "aimed at students or student clubs", @"student\w*|erasmus|\bcampus\b"),
        new("religion", Topic, "religious services, church, mosque, temple or prayer", @"religi\w*|\bmis\b|eucharist\w*|gebed|prayer|church service|kerkdienst|moskee|mosque|synagoge|synagogue|tempel|temple"),
        new("politics", Topic, "politics, debates, elections, demonstrations or protests", @"politi\w*|debat\w*|\bdebate\b|verkiezing\w*|election|betoging|manifestatie|protest\w*"),
        new("history", Topic, "history, heritage, archaeology or historical walks", @"geschied\w*|\bhistor\w*|erfgoed|heritage|archeolog\w*|archaeolog\w*"),
        new("architecture", Topic, "architecture, design or interior design", @"architect\w*|\bdesign\w*|interieur|interior"),
        new("nature", Topic, "nature, walks, hiking, birdwatching or gardens", @"\bnatuur\w*|\bnature\b|\bwandel\w*|\bhik\w+|vogel\w*|bird ?watch\w*|botanisch\w*|\btuin\w*|\bgarden\w*"),
        new("cycling", Topic, "cycling events, bike tours or bike markets", @"\bfiets\w*|\bcycl\w*|\bbike\w*|wieler\w*|\bvelo\b"),
        new("running", Topic, "running events, marathons, trail runs or jogging groups", @"\bloop(?:wedstrijd|tocht|club)?\b|\brun(?:ning)?\b|marathon|jogging|\btrail\b|\b\d+ ?km\b"),
        new("crafts", Topic, "crafts and making: knitting, ceramics, sewing, DIY or weaving", @"knutsel\w*|handwerk\w*|\bcrafts?\b|\bdiy\b|\bbrei\w*|knitting|ceramic\w*|keramiek|pottery|weaving|\bnaai\w*|sewing|macram[eé]"),
        new("fashion", Topic, "fashion, vintage, thrift or second-hand clothing", @"\bmode\b|fashion|vintage|thrift|kleding\w*|clothing|second[ -]?hand|kringloop|upcycl\w*"),
        new("motors", Topic, "cars, motorbikes, classic cars or a motor show", @"\bauto\b|\bautos\b|oldtimer\w*|\bmotor\w*|car show|classic cars?|motorcycle"),
    ];

    public static readonly IReadOnlyDictionary<string, TagSeed> ByTag = All.ToDictionary(s => s.Tag);
}
