namespace PipouGames.Core;

/// <summary>Une partie mesurée par PipouGames. Seul le PC qui l'a comptée la fait grandir.</summary>
public sealed class Play
{
    public string Pc { get; set; } = "";
    public string Game { get; set; } = "";
    /// <summary>En heure universelle : un changement d'heure ne fausse rien.</summary>
    public DateTime Start { get; set; }
    public DateTime End { get; set; }
    /// <summary>Temps vraiment joué, sans les mises en veille.</summary>
    public double Seconds { get; set; }
    /// <summary>Suite d'une partie commencée avant minuit : chaque jour garde son propre temps.</summary>
    public bool Continues { get; set; }
}

/// <summary>Le journal : quel jour, à quel jeu, combien de temps.</summary>
public static class Journal
{
    /// <summary>Un jeu relancé dans ce délai continue la même partie.</summary>
    static readonly TimeSpan Pause = TimeSpan.FromMinutes(10);

    public static DateTime Day(Play play) => play.Start.ToLocalTime().Date;

    /// <param name="now">En heure universelle.</param>
    public static void Record(LibraryFile data, string game, DateTime now, double seconds)
    {
        if (seconds <= 0) return;
        var last = data.Plays.Where(p => p.Game == game && p.Pc == data.PcId).MaxBy(p => p.End);
        var follows = last is not null && now >= last.End && now - last.End < Pause;
        var today = now.ToLocalTime().Date;
        if (follows && Day(last!) == today)
        {
            last!.End = now;
            last.Seconds += seconds;
            return;
        }
        var midnight = today.ToUniversalTime();
        var start = now.AddSeconds(-seconds);
        data.Plays.Add(new Play { Pc = data.PcId ?? "", Game = game, Start = start < midnight ? midnight : start, End = now, Seconds = seconds, Continues = follows });
    }

    /// <summary>Ajoute les parties d'une autre copie, sans jamais compter la même deux fois.</summary>
    public static void Combine(LibraryFile mine, LibraryFile other)
    {
        var known = new Dictionary<(string, string, DateTime), Play>();
        foreach (var play in mine.Plays) known[Key(play)] = play;
        foreach (var o in other.Plays)
        {
            if (!known.TryGetValue(Key(o), out var play))
            {
                known[Key(o)] = play = new Play { Pc = o.Pc, Game = o.Game, Start = o.Start, End = o.End, Seconds = o.Seconds, Continues = o.Continues };
                mine.Plays.Add(play);
            }
            else if (o.Seconds > play.Seconds) (play.Seconds, play.End) = (o.Seconds, o.End);
        }
    }

    static (string, string, DateTime) Key(Play p) => (p.Pc, p.Game, p.Start);

    /// <summary>Retire ce qui n'a pas de sens : un fichier reçu peut être abîmé.</summary>
    public static List<Play> Clean(List<Play>? plays) => (plays ?? new()).Where(p =>
        p is { Pc: not null, Game.Length: > 0, Seconds: > 0 and <= 90_000 } && p.Start.Year > 2000 && p.Start < DateTime.UtcNow.AddDays(2)).ToList();

    /// <summary>Parties terminées ou en cours, la plus récente d'abord. Une partie coupée à minuit n'en fait qu'une.</summary>
    public static List<Play> Sessions(IEnumerable<Play> plays)
    {
        var all = new List<Play>();
        foreach (var group in plays.GroupBy(p => (p.Pc, p.Game)))
        {
            Play? current = null;
            foreach (var p in group.OrderBy(p => p.Start))
            {
                if (p.Continues && current is not null && p.Start - current.End < Pause)
                {
                    current.End = p.End;
                    current.Seconds += p.Seconds;
                }
                else all.Add(current = new Play { Pc = p.Pc, Game = p.Game, Start = p.Start, End = p.End, Seconds = p.Seconds });
            }
        }
        return all.OrderByDescending(p => p.Start).ToList();
    }
}
