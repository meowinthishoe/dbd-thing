namespace Lantern.Core;

/// <summary>Who can be played, as of December 2026. Names that are missing can be typed on the page.</summary>
public static class Roster
{
    public static readonly string[] Killers =
    [
        "The Animatronic", "The Artist", "The Blight", "The Cannibal", "The Cenobite", "The Clown", "The Dark Lord", "The Deathslinger", "The Demogorgon", "The Doctor",
        "The Dredge", "The Executioner", "The First", "The Ghost Face", "The Ghoul", "The Good Guy", "The Hag", "The Hillbilly", "The Houndmaster", "The Huntress",
        "The Judgment", "The Knight", "The Krasue", "The Legion", "The Lich", "The Mastermind", "The Nemesis", "The Nightmare", "The Nurse", "The Oni", "The Onryō",
        "The Pig", "The Plague", "The Shape", "The Singularity", "The Skull Merchant", "The Slasher", "The Spirit", "The Terrifier", "The Trapper", "The Trickster",
        "The Twins", "The Unknown", "The Wraith", "The Xenomorph",
    ];

    public static readonly string[] Survivors =
    [
        "Ace Visconti", "Ada Wong", "Adam Francis", "Aestri Yazar", "Alan Wake", "Ashley J. Williams", "Aurora Stardotter", "Cheryl Mason", "Claudette Morel",
        "David King", "Detective Tapp", "Dustin Henderson", "Dwight Fairfield", "Eleven", "Ellen Ripley", "Élodie Rakoto", "Felix Richter", "Feng Min", "Gabriel Soma",
        "Haddie Kaur", "Jake Park", "Jane Romero", "Jeff Johansen", "Jill Valentine", "Jonah Vasquez", "Kate Denson", "Kwon Tae-young", "Lara Croft", "Laurie Strode",
        "Lee Yun-jin", "Leon S. Kennedy", "Meg Thomas", "Michonne Grimes", "Mikaela Reid", "Nancy Wheeler", "Nea Karlsson", "Nicolas Cage", "Orela Rose",
        "Quentin Smith", "Rebecca Chambers", "Renato Lyra", "Rick Grimes", "Sable Ward", "Shane Wiigwaas", "Sienna Shaw", "Steve Harrington", "Taurie Cain",
        "Thalita Lyra", "Trevor Belmont", "Vee Boonyasak", "Vittorio Toscano", "William \"Bill\" Overbeck", "Yoichi Asakawa", "Yui Kimura", "Zarina Kassir",
    ];

    /// <summary>For the wheel: killers often picked for a 1v1. Only a start, everybody can change it.</summary>
    public static readonly string[] Duelists =
        ["The Blight", "The Nurse", "The Hillbilly", "The Oni", "The Spirit", "The Huntress", "The Deathslinger", "The Wraith", "The Demogorgon", "The Legion", "The Slasher", "The Mastermind"];
}
