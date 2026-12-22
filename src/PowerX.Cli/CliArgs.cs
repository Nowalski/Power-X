using System.Globalization;

namespace PowerX.Cli;

/// <summary>
/// The CLI's exit codes. Help prints the same table, and scripts can rely on it.
/// </summary>
internal static class ExitCodes
{
    /// <summary>The command did what was asked.</summary>
    public const int Ok = 0;

    /// <summary>The command ran but failed, or what was asked for was not found.</summary>
    public const int Failed = 1;

    /// <summary>The command line was wrong: unknown command or option, missing or invalid value.</summary>
    public const int Usage = 2;

    /// <summary>Stopped with Ctrl+C before it finished (the shell convention for SIGINT).</summary>
    public const int Cancelled = 130;
}

/// <summary>
/// A small, strict parser for one command's arguments. Each command names the switches it
/// accepts (<c>flags</c>, no value) and the options that take a value; anything else starting
/// with <c>-</c> is an error instead of being silently ignored, and an option without its value
/// is an error instead of quietly falling back to a default. Option names are matched
/// case-insensitively, <c>--name=value</c> works as well as <c>--name value</c>, and <c>--</c>
/// ends option parsing (so a path that starts with a dash can still be passed).
/// Pure: no console output, so it is unit-tested directly.
/// </summary>
internal sealed class CliArgs
{
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly List<string> _positionals = [];

    private CliArgs() { }

    /// <summary>Arguments that are not options, in order.</summary>
    public IReadOnlyList<string> Positionals => _positionals;

    /// <summary>The first problem found, as a sentence fragment for "error: ...", or null.</summary>
    public string? Error { get; private set; }

    public bool Ok => Error is null;

    public static CliArgs Parse(
        IReadOnlyList<string> args,
        IEnumerable<string>? flags = null,
        IEnumerable<string>? options = null,
        int maxPositionals = 0)
    {
        var known = new HashSet<string>(flags ?? [], StringComparer.OrdinalIgnoreCase);
        var valued = new HashSet<string>(options ?? [], StringComparer.OrdinalIgnoreCase);
        var r = new CliArgs();
        bool endOfOptions = false;

        for (int i = 0; i < args.Count; i++)
        {
            string a = args[i];
            if (endOfOptions || !LooksLikeOption(a))
            {
                r._positionals.Add(a);
                continue;
            }
            if (a == "--")
            {
                endOfOptions = true;
                continue;
            }

            string name = a, inline = null!;
            bool hasInline = false;
            int eq = a.IndexOf('=');
            if (eq > 0)
            {
                name = a[..eq];
                inline = a[(eq + 1)..];
                hasInline = true;
            }
            string key = name.ToLowerInvariant();

            if (known.Contains(key))
            {
                if (hasInline) return r.Fail($"{key} does not take a value");
                r._flags.Add(key);
            }
            else if (valued.Contains(key))
            {
                string? value = hasInline ? inline
                    : i + 1 < args.Count && !IsOptionName(args[i + 1]) ? args[++i]
                    : null;
                if (string.IsNullOrWhiteSpace(value)) return r.Fail($"{key} needs a value");
                r._values[key] = value;
            }
            else
            {
                return r.Fail($"unknown option {name}");
            }
        }

        if (r._positionals.Count > maxPositionals)
            return r.Fail(maxPositionals == 0
                ? $"unexpected argument '{r._positionals[0]}'"
                : $"unexpected argument '{r._positionals[maxPositionals]}'");
        return r;
    }

    /// <summary>A help switch: <c>-h</c>, <c>--help</c>, <c>-?</c> or <c>/?</c>.</summary>
    public static bool IsHelp(string a) => a is "-h" or "--help" or "-?" or "/?";

    /// <summary>
    /// True when a command's arguments ask for help. Only options count, so anything after
    /// <c>--</c> is an argument even when it reads "-h" (a file of that name, say).
    /// </summary>
    public static bool WantsHelp(IEnumerable<string> args)
    {
        foreach (var a in args)
        {
            if (a == "--") return false;
            if (IsHelp(a)) return true;
        }
        return false;
    }

    /// <summary>True for <c>--x</c> or <c>-x</c>; a lone dash or a negative number is a value.</summary>
    private static bool LooksLikeOption(string a) =>
        a.Length > 1 && a[0] == '-' && !(char.IsDigit(a[1]) || a[1] == '.');

    /// <summary>The token after an option is taken as its value unless it is itself an option name.</summary>
    private static bool IsOptionName(string a) => a == "--" || (LooksLikeOption(a) && a.StartsWith("--", StringComparison.Ordinal));

    private CliArgs Fail(string message)
    {
        Error ??= message;
        return this;
    }

    public bool Has(string flag) => _flags.Contains(flag.ToLowerInvariant());

    public string? Value(string option) => _values.GetValueOrDefault(option.ToLowerInvariant());

    /// <summary>
    /// A whole-number option: the default when absent, otherwise it must parse and lie in
    /// [min, max]. On a bad value <see cref="Error"/> is set and the default is returned.
    /// </summary>
    public int Int(string option, int defaultValue, int min, int max)
    {
        string? raw = Value(option);
        if (raw is null) return defaultValue;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v))
        {
            Fail($"{option.ToLowerInvariant()} needs a whole number (got \"{raw}\")");
            return defaultValue;
        }
        if (v < min || v > max)
        {
            Fail($"{option.ToLowerInvariant()} must be between {min} and {max} (got {v})");
            return defaultValue;
        }
        return v;
    }

    /// <summary>
    /// An option restricted to a fixed set of words (case-insensitive). Returns the matching
    /// word as written in <paramref name="allowed"/>, the default when absent, or sets
    /// <see cref="Error"/>.
    /// </summary>
    public string Choice(string option, string defaultValue, params string[] allowed)
    {
        string? raw = Value(option);
        if (raw is null) return defaultValue;
        foreach (var a in allowed)
            if (a.Equals(raw, StringComparison.OrdinalIgnoreCase)) return a;
        Fail($"{option.ToLowerInvariant()} must be one of {string.Join(", ", allowed)} (got \"{raw}\")");
        return defaultValue;
    }

    /// <summary>At most one of these switches may be given; sets <see cref="Error"/> otherwise.</summary>
    public void OneOf(params string[] flags)
    {
        var given = flags.Where(Has).ToList();
        if (given.Count > 1) Fail($"{given[0]} and {given[1]} cannot be used together");
    }

    /// <summary>
    /// An option that only means something next to one of <paramref name="others"/>: given alone it
    /// would be ignored without a word, so it sets <see cref="Error"/>.
    /// </summary>
    public void OnlyWith(string option, params string[] others)
    {
        if (Value(option) is null) return;
        if (!others.Any(o => Has(o) || Value(o) is not null))
            Fail($"{option.ToLowerInvariant()} goes with {string.Join(" or ", others)}");
    }

    /// <summary>
    /// A folder typed on the command line. <c>"D:\"</c> in quotes reaches the program as <c>D:"</c>
    /// (the backslash escapes the closing quote), and a bare <c>D:</c> means "the current folder on D"
    /// to Windows; both are meant as the folder or drive that was typed. A quote cannot be part of
    /// a Windows path, so dropping it loses nothing.
    /// </summary>
    public static string FolderPath(string typed)
    {
        string p = typed.TrimEnd('"');
        return p.Length == 2 && p[1] == ':' && char.IsAsciiLetter(p[0]) ? p + "\\" : p;
    }

    /// <summary>
    /// A duration written as a number with an optional unit: <c>7</c> or <c>7d</c> (days),
    /// <c>2w</c> (weeks), <c>48h</c> (hours). Returns whole days, at least 1, at most
    /// <paramref name="maxDays"/>; sets <see cref="Error"/> on anything else.
    /// </summary>
    public int Days(string option, int defaultDays, int maxDays)
    {
        string? raw = Value(option);
        if (raw is null) return defaultDays;
        string v = raw.Trim().ToLowerInvariant();
        char unit = v.Length > 0 && char.IsLetter(v[^1]) ? v[^1] : 'd';
        string digits = char.IsLetter(v.Length > 0 ? v[^1] : ' ') ? v[..^1] : v;
        if (unit is not ('d' or 'w' or 'h')
            || digits.Length == 0 || digits.Length > 6 || !digits.All(char.IsAsciiDigit))
        {
            Fail($"{option.ToLowerInvariant()} needs a duration like 7d, 2w or 48h (got \"{raw}\")");
            return defaultDays;
        }
        long n = long.Parse(digits, CultureInfo.InvariantCulture);
        long days = unit switch { 'w' => n * 7, 'h' => (n + 23) / 24, _ => n };
        if (days < 1 || days > maxDays)
        {
            Fail($"{option.ToLowerInvariant()} must be between 1 day and {maxDays} days (got \"{raw}\")");
            return defaultDays;
        }
        return (int)days;
    }
}
