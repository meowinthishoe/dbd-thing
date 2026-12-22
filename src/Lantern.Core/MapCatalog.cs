namespace Lantern.Core;

/// <summary>One map layout. <see cref="Variant"/> is the number behind the name (Coal Tower II = 2), 1 when there is none.</summary>
/// <param name="Aliases">Other names for the same map: short names used on callout pictures and sites.</param>
public sealed record MapInfo(string Id, string Name, string Realm, int Variant, string[] Aliases)
{
    public override string ToString() => Name;
}

/// <summary>The maps of the game, with the names the English client shows at the start of a trial.</summary>
public static class MapCatalog
{
    private static readonly string[] Numerals = ["", "I", "II", "III", "IV", "V"];

    public static IReadOnlyList<MapInfo> All { get; } = Build();

    private static List<MapInfo> Build()
    {
        var maps = new List<MapInfo>();

        // variants > 1: the game numbers the layouts (NAME, NAME II, …)
        void Add(string realm, string name, int variants = 1, params string[] aliases)
        {
            for (var v = 1; v <= variants; v++)
            {
                var label = v == 1 && !name.StartsWith("Badham", StringComparison.Ordinal) ? name : $"{name} {Numerals[v]}";
                maps.Add(new MapInfo(NameText.Slug(label), label, realm, v, aliases));
            }
        }

        const string macMillan = "The MacMillan Estate";
        Add(macMillan, "Coal Tower", 2);
        Add(macMillan, "Groaning Storehouse", 2);
        Add(macMillan, "Ironworks of Misery", 2);
        Add(macMillan, "Shelter Woods", 2);
        Add(macMillan, "Suffocation Pit", 2);

        const string autohaven = "Autohaven Wreckers";
        Add(autohaven, "Azarov's Resting Place");
        Add(autohaven, "Blood Lodge");
        Add(autohaven, "Gas Heaven");
        Add(autohaven, "Wreckers' Yard", 1, "Wreckers");
        Add(autohaven, "Wretched Shop");

        const string coldwind = "Coldwind Farm";
        Add(coldwind, "Fractured Cowshed");
        Add(coldwind, "Rancid Abattoir");
        Add(coldwind, "Rotten Fields");
        Add(coldwind, "The Thompson House", 1, "Thompson House");
        Add(coldwind, "Torment Creek");

        Add("Crotus Prenn Asylum", "Disturbed Ward");
        Add("Crotus Prenn Asylum", "Father Campbell's Chapel", 1, "Campbells Chapel", "Chapel");
        Add("Haddonfield", "Lampkin Lane", 1, "Haddonfield");
        Add("Backwater Swamp", "The Pale Rose", 1, "Pale Rose");
        Add("Backwater Swamp", "Grim Pantry");
        Add("Léry's Memorial Institute", "Treatment Theatre", 1, "Lerys", "Lerys Memorial Institute", "Treatment Theater");
        Add("Red Forest", "Mother's Dwelling");
        Add("Red Forest", "The Temple of Purgation", 1, "Temple of Purgation");
        Add("Springwood", "Badham Preschool", 5, "Preschool", "Badham");
        Add("Gideon Meat Plant", "The Game", 1, "Gideon Meat Plant", "Gideon");
        Add("Yamaoka Estate", "Family Residence", 2);
        Add("Yamaoka Estate", "Sanctum of Wrath", 2);
        Add("Ormond", "Mount Ormond Resort", 3, "Ormond", "Ormond Resort");
        Add("Ormond", "Ormond Lake Mine", 1, "Lake Mine");
        Add("Hawkins National Laboratory", "The Underground Complex", 1, "Hawkins", "Underground Complex", "Hawkins National Laboratory", "Hawkins Lab");
        Add("Grave of Glenvale", "Dead Dawg Saloon", 1, "Dead Dawg");
        Add("Silent Hill", "Midwich Elementary School", 1, "Midwich", "Midwich Elementary");
        Add("Raccoon City", "Raccoon City Police Station East Wing", 1, "RPD East Wing", "RPD East");
        Add("Raccoon City", "Raccoon City Police Station West Wing", 1, "RPD West Wing", "RPD West");
        Add("Forsaken Boneyard", "Eyrie of Crows");
        Add("Forsaken Boneyard", "Dead Sands");
        Add("Withered Isle", "Garden of Joy");
        Add("Withered Isle", "Greenville Square");
        Add("Withered Isle", "Freddy Fazbear's Pizza", 1, "Freddy Fazbears", "FNAF");
        Add("Withered Isle", "Fallen Refuge");
        Add("The Decimated Borgo", "The Shattered Square", 1, "Shattered Square");
        Add("The Decimated Borgo", "Forgotten Ruins");
        Add("Dvarka Deepwood", "Toba Landing");
        Add("Dvarka Deepwood", "Nostromo Wreckage");
        Add("Sleepless District", "Trickster's Delusion");
        Add("The Subdivisions", "Hartshorne Mall");
        return maps;
    }

    public static MapInfo? ById(string? id) => id is null ? null : All.FirstOrDefault(m => m.Id == id);
}
