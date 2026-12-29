namespace Lantern.Core;

/// <summary>
/// The pictures of the killers, the survivors and a few perks, for the overlays. They belong to the makers of the game and
/// are not part of this program: each one is fetched from the wiki on this PC when an overlay shows it for the first time,
/// and kept.
/// </summary>
public sealed class GamePictures(HttpClient http, string folder)
{
    /// <summary>In the order of <see cref="Roster"/>.</summary>
    private static readonly string[] Killers =
    [
        "K40_TheAnimatronic", "K26_TheArtist", "K21_TheBlight", "K09_TheCannibal", "K25_TheCenobite", "K12_TheClown", "K37_TheDarkLord", "K19_TheDeathslinger", "K17_TheDemogorgon",
        "K07_TheDoctor", "K28_TheDredge", "K20_TheExecutioner", "K42_TheFirst", "K16_TheGhostFace", "K39_TheGhoul", "K34_TheGoodGuy", "K06_TheHag", "K03_TheHillbilly",
        "K38_TheHoundmaster", "K08_TheHuntress", "K44_TheJudgment", "K30_TheKnight", "K41_TheKrasue", "K14_TheLegion", "K36_TheLich", "K29_TheMastermind", "K24_TheNemesis",
        "K10_TheNightmare", "K04_TheNurse", "K18_TheOni", "K27_TheOnryo", "K11_ThePig", "K15_ThePlague", "K05_TheShape", "K32_TheSingularity", "K31_TheSkullMerchant",
        "K43_TheSlasher", "K13_TheSpirit", "K45_TheTerrifier", "K01_TheTrapper", "K23_TheTrickster", "K22_TheTwins", "K35_TheUnknown", "K02_TheWraith", "K33_TheXenomorph",
    ];

    private static readonly string[] Survivors =
    [
        "S07_AceVisconti", "S32_AdaWong", "S14_AdamFrancis", "S42_TheTroupe", "S40_AlanWake", "S17_AshWilliams", "S54_AuroraStardotter", "S22_CherylMason", "S03_ClaudetteMorel",
        "S10_DavidKing", "S12_DavidTapp", "S50_DustinHenderson", "S01_DwightFairfield", "S51_Eleven", "S39_EllenRipley", "S24_ElodieRakoto", "S23_FelixRichter", "S09_FengMin",
        "S37_GabrielSoma", "S31_HaddieKaur", "S04_JakePark", "S16_JaneRomero", "S15_JeffJohansen", "S26_JillValentine", "S29_JonahVasquez", "S13_KateDenson", "S52_KwonTae-young",
        "S43_LaraCroft", "S06_LaurieStrode", "S25_LeeYun-jin", "S27_LeonScottKennedy", "S02_MegThomas", "S48_MichonneGrimes", "S28_MikaelaReid", "S18_NancyWheeler", "S05_NeaKarlsson",
        "S38_NicolasCage", "S46_OrelaRose", "S11_QuentinSmith", "S33_RebeccaChambers", "S36_RenatoLyra", "S47_RickGrimes", "S41_SableWard", "S53_ShaneWiigwaas", "S55_SiennaShaw",
        "S19_SteveHarrington", "S45_TaurieCain", "S35_ThalitaLyra", "S44_TrevorBelmont", "S49_VeeBoonyasak", "S34_VittorioToscano", "S08_BillOverbeck", "S30_YoichiAsakawa", "S20_YuiKimura",
        "S21_ZarinaKassir",
    ];

    /// <summary>For timers, by the beginning of their name.</summary>
    private static readonly (string Name, string File)[] Signs =
    [
        ("Borrowed Time", "IconPerks_borrowedTime"), ("Unhook protection", "IconHelp_safeUnhook"), ("Decisive Strike", "IconPerks_decisiveStrike"), ("Off the Record", "IconPerks_offTheRecord"),
        ("Made for This", "IconPerks_madeForThis"), ("We're Gonna Live", "IconPerks_wereGonnaLiveForever"), ("Corrupt Intervention", "IconPerks_corruptIntervention"),
        ("Dragon's Grip", "IconPerks_dragonsGrip"), ("Dead Man's Switch", "IconPerks_deadMansSwitch"), ("Bamboozle", "IconPerks_bamboozle"), ("Reassurance", "IconPerks_reassurance"),
        ("Hook stage", "IconHelpLoading_hook"), ("Victor", "IconPowers_bloodBond_victor"), ("Wiggle", "IconHelp_carrySurvivor"), ("Blood Fury", "IconPowers_yamaokasWrath_demon"),
    ];

    private const int Largest = 4 * 1024 * 1024;
    private static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

    private readonly Dictionary<string, DateTime> _asked = [];
    private readonly SemaphoreSlim _few = new(1);             // one after the other: the site does not like haste

    /// <summary>One has arrived. Not on the thread of the window.</summary>
    public event Action? Came;

    /// <summary>The name of the picture, or null for somebody who has none.</summary>
    public static string? Of(string name)
    {
        if (Array.IndexOf(Roster.Killers, name) is >= 0 and var k) return Killers[k] + "_Portrait";
        if (Array.IndexOf(Roster.Survivors, name) is >= 0 and var s) return Survivors[s] + "_Portrait";
        return Signs.FirstOrDefault(x => name.StartsWith(x.Name, StringComparison.OrdinalIgnoreCase)).File;
    }

    /// <summary>A perk is shown in its frame, everything else as it is.</summary>
    public static bool IsPerk(string name) => Of(name)?.StartsWith("IconPerks_", StringComparison.Ordinal) == true;

    /// <summary>Where the picture is. null when there is none, or not yet: then it is fetched, and <see cref="Came"/> says when.</summary>
    public string? Find(string name)
    {
        if (Of(name) is not { } file) return null;
        var path = Path.Combine(folder, file + ".png");
        if (File.Exists(path)) return path;
        lock (_asked)
        {
            if (_asked.TryGetValue(file, out var at) && DateTime.UtcNow - at < Again) return null;
            _asked[file] = DateTime.UtcNow;
        }
        _ = Task.Run(() => Fetch(file, path));
        return null;
    }

    private async Task<byte[]> Get(string file)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var ask = new HttpRequestMessage(HttpMethod.Get, $"https://{GuardedHandler.Wiki}/images/{file}.png");
            ask.Headers.TryAddWithoutValidation("User-Agent", "Lantern");             // the site answers nobody without a name
            using var answer = await http.SendAsync(ask).ConfigureAwait(false);
            if (answer.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt < 4) { await Task.Delay(TimeSpan.FromSeconds(4 * attempt)).ConfigureAwait(false); continue; }
            answer.EnsureSuccessStatusCode();
            return await answer.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
    }

    private async Task Fetch(string file, string path)
    {
        await _few.WaitAsync().ConfigureAwait(false);
        try
        {
            var data = await Get(file).ConfigureAwait(false);
            if (data.Length > Largest || !data.AsSpan().StartsWith(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' })) return;
            Directory.CreateDirectory(folder);
            await File.WriteAllBytesAsync(path + ".new", data).ConfigureAwait(false);
            File.Move(path + ".new", path, overwrite: true);
            Came?.Invoke();
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException) { }   // the overlay does without
        finally { _few.Release(); }
    }
}
