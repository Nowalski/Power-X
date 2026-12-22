using Microsoft.Win32;

namespace PowerX.Core.Tweaks;

public enum RegistryHive2 { CurrentUser, LocalMachine, ClassesRoot, Users }

/// <summary>
/// One registry value this tweak owns. <see cref="AppliedValue"/> is set when the tweak is on;
/// <see cref="DefaultValue"/> is what Windows ships (null = the value does not exist by default,
/// so revert deletes it). Set <see cref="DeleteKeyTreeOnRevert"/> when the *presence of the key*
/// (not a value) is what activates the tweak — e.g. the Win11 classic context-menu shim.
/// </summary>
public sealed record RegistryValueSpec(
    RegistryHive2 Hive,
    string SubKey,
    string Name,
    RegistryValueKind Kind,
    object AppliedValue,
    object? DefaultValue)
{
    public bool DeleteKeyTreeOnRevert { get; init; }

    /// <summary>
    /// Other live values that are also what Windows ships, besides <see cref="DefaultValue"/>
    /// (or an absent value). Some PCs come with the value set and others without it, and both
    /// must read as Default. For such a spec, Apply remembers which of these was there and
    /// Revert puts that one back, instead of always writing <see cref="DefaultValue"/>.
    /// </summary>
    public IReadOnlyList<object> OtherDefaults { get; init; } = [];
}

/// <summary>
/// Generic reversible registry tweak. Detection compares the live value against
/// <see cref="RegistryValueSpec.AppliedValue"/> / <see cref="RegistryValueSpec.DefaultValue"/>.
/// A tweak with multiple values is "Applied" only when every value matches its applied state.
/// </summary>
public sealed class RegistryTweakOperation(params RegistryValueSpec[] values) : ITweakOperation
{
    private readonly RegistryValueSpec[] _values = values.Length > 0
        ? values
        : throw new ArgumentException("At least one value spec required", nameof(values));

    public TweakState Detect(TweakContext context)
    {
        int applied = 0, def = 0;
        foreach (var v in _values)
        {
            var (live, liveKind) = ReadValue(v);

            // An absent value means "Windows' shipped behaviour" — i.e. the default — unless
            // this tweak's *applied* state is itself "value absent" (AppliedValue == null).
            if (live is null)
            {
                if (v.AppliedValue is null) applied++;
                else def++;
                continue;
            }

            if (ValueEquals(live, liveKind, v.AppliedValue, v.Kind)) applied++;
            else if (DefaultChoice(live, liveKind, exists: true, v) is not null) def++;
        }
        if (applied == _values.Length) return TweakState.Applied;
        if (def == _values.Length) return TweakState.Default;
        return TweakState.Custom;
    }

    public TweakOutcome Apply(TweakContext context) => Write(context, revert: false);

    public TweakOutcome Revert(TweakContext context) => Write(context, revert: true);

    public bool Verify(TweakContext context)
    {
        var state = Detect(context);
        return state is TweakState.Applied or TweakState.Default;
    }

    private TweakOutcome Write(TweakContext context, bool revert)
    {
        var target = revert ? TweakState.Default : TweakState.Applied;
        var snapshots = new List<WriteSnapshot>(_values.Length);

        try
        {
            if (Detect(context) == target) return TweakOutcome.NoChange(target);
            if (context.DryRun) return TweakOutcome.Ok(target, "dry-run");

            foreach (var v in _values)
            {
                var snapshot = Capture(v);
                object? revertValue = revert ? RevertValue(v, ReadPriorDefault(v)) : null;
                var expected = ExpectedAfterWrite(v, revert, revertValue);
                snapshots.Add(new WriteSnapshot(snapshot, expected, Attempted: true));
                WriteValue(v, revert, revertValue);
            }

            var result = Detect(context);
            if (result != target)
                throw new InvalidOperationException($"Post-write state was {result}, expected {target}.");
            foreach (var snap in snapshots)
            {
                var original = snap.Original;
                if (original.Spec.OtherDefaults.Count == 0) continue;
                StorePriorDefault(original.Spec, revert ? null
                    : DefaultChoice(original.Value, original.Kind ?? RegistryValueKind.Unknown, original.ValueExisted, original.Spec));
            }
            return TweakOutcome.Ok(result);
        }
        catch (Exception ex)
        {
            var compensationErrors = Compensate(snapshots);
            if (snapshots.Any(s => s.Expected.KeyAbsent))
                compensationErrors.Add("A deleted subkey may have contained other values that were not captured.");
            TweakState observed;
            try { observed = Detect(context); }
            catch { observed = TweakState.Unknown; }

            string reason = ex is UnauthorizedAccessException or System.Security.SecurityException
                ? DeniedReason(context.IsElevated)
                : ex.Message;
            if (snapshots.Count == 0)
                reason += " No writes were made.";
            else if (compensationErrors.Count == 0)
                reason += " Earlier writes were rolled back where the live values still matched this attempt.";
            else
                reason += " Compensation was incomplete: " + string.Join("; ", compensationErrors);
            reason += $" Live state after the attempt: {observed}.";
            return new TweakOutcome(false, observed, reason);
        }
    }

    /// <summary>Why a write was refused. Elevated, asking for elevation is wrong: Windows itself
    /// guards a few values (the Widgets button on recent builds, for one) even from administrators.</summary>
    internal static string DeniedReason(bool elevated) => elevated
        ? "Windows refused the change, even with administrator rights: this setting is protected by Windows or by a policy. Try changing it in Windows Settings."
        : "Windows denied permission (elevation required).";

    private static void WriteValue(RegistryValueSpec v, bool revert, object? revertValue)
    {
        using var root = OpenRoot(v.Hive);
        if (revert && v.DeleteKeyTreeOnRevert)
        {
            root.DeleteSubKeyTree(v.SubKey, throwOnMissingSubKey: false);
            return;
        }

        object? value = revert ? revertValue : v.AppliedValue;
        if (value is null)
        {
            using var key = root.OpenSubKey(v.SubKey, writable: true);
            key?.DeleteValue(v.Name, throwOnMissingValue: false);
            return;
        }

        using var writable = root.CreateSubKey(v.SubKey, writable: true);
        writable.SetValue(v.Name, value, v.Kind);
    }

    private static CapturedValue Capture(RegistryValueSpec v)
    {
        using var root = OpenRoot(v.Hive);
        using var key = root.OpenSubKey(v.SubKey);
        if (key is null) return new CapturedValue(v, KeyExisted: false, ValueExisted: false, null, null);

        bool exists = key.GetValueNames().Any(name => name.Equals(v.Name, StringComparison.OrdinalIgnoreCase));
        if (!exists) return new CapturedValue(v, KeyExisted: true, ValueExisted: false, null, null);

        var kind = key.GetValueKind(v.Name);
        var value = key.GetValue(v.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new CapturedValue(v, KeyExisted: true, ValueExisted: true, value, kind);
    }

    private static ExpectedValue ExpectedAfterWrite(RegistryValueSpec v, bool revert, object? revertValue)
    {
        bool keyAbsent = revert && v.DeleteKeyTreeOnRevert;
        object? value = revert ? revertValue : v.AppliedValue;
        return new ExpectedValue(
            KeyAbsent: keyAbsent,
            ValueExists: !keyAbsent && value is not null,
            Value: value,
            Kind: !keyAbsent && value is not null ? v.Kind : null);
    }

    private static List<string> Compensate(List<WriteSnapshot> snapshots)
    {
        var errors = new List<string>();
        foreach (var snapshot in snapshots.AsEnumerable().Reverse())
        {
            try
            {
                var original = snapshot.Original;
                var current = Capture(original.Spec);
                if (MatchesOriginal(original, current)) continue;

                if (!MatchesExpected(snapshot.Expected, current))
                {
                    // A failed write may have created an empty key before failing at SetValue.
                    // Remove only that newly-created empty key; never remove concurrent content.
                    if (!original.KeyExisted && current.KeyExisted && !current.ValueExisted && snapshot.Attempted)
                    {
                        using var root = OpenRoot(original.Spec.Hive);
                        root.DeleteSubKey(original.Spec.SubKey, throwOnMissingSubKey: false);
                        continue;
                    }

                    errors.Add($"{original.Spec.Hive}\\{original.Spec.SubKey}\\{original.Spec.Name} changed after the write and was left untouched");
                    continue;
                }

                Restore(original);
            }
            catch (Exception ex)
            {
                errors.Add($"{snapshot.Original.Spec.Hive}\\{snapshot.Original.Spec.SubKey}\\{snapshot.Original.Spec.Name}: {ex.Message}");
            }
        }
        return errors;
    }

    private static bool MatchesOriginal(CapturedValue original, CapturedValue current) =>
        original.KeyExisted == current.KeyExisted &&
        original.ValueExisted == current.ValueExisted &&
        (!original.ValueExisted ||
         (original.Kind == current.Kind && ExactValueEquals(original.Value, current.Value)));

    private static bool MatchesExpected(ExpectedValue expected, CapturedValue current)
    {
        if (expected.KeyAbsent) return !current.KeyExisted;
        if (!expected.ValueExists)
            return current.KeyExisted && !current.ValueExisted;
        return current.ValueExisted && current.Kind == expected.Kind && ExactValueEquals(current.Value, expected.Value);
    }

    private static void Restore(CapturedValue original)
    {
        using var root = OpenRoot(original.Spec.Hive);
        if (!original.KeyExisted)
        {
            using (var key = root.OpenSubKey(original.Spec.SubKey, writable: true))
                key?.DeleteValue(original.Spec.Name, throwOnMissingValue: false);
            root.DeleteSubKey(original.Spec.SubKey, throwOnMissingSubKey: false);
            return;
        }

        using var writable = root.CreateSubKey(original.Spec.SubKey, writable: true);
        if (original.ValueExisted)
            writable.SetValue(original.Spec.Name, original.Value!, original.Kind!.Value);
        else
            writable.DeleteValue(original.Spec.Name, throwOnMissingValue: false);
    }

    /// <summary>Marks "the value was absent" in <see cref="DefaultChoice"/> and the store.</summary>
    internal const int AbsentChoice = -1;

    /// <summary>
    /// Which of a spec's default values a live value is: <see cref="AbsentChoice"/> when absent,
    /// 0 for <see cref="RegistryValueSpec.DefaultValue"/>, n for <c>OtherDefaults[n - 1]</c>, or
    /// null when it is none of them (Applied or Custom).
    /// </summary>
    internal static int? DefaultChoice(object? live, RegistryValueKind liveKind, bool exists, RegistryValueSpec v)
    {
        if (!exists || live is null) return AbsentChoice;
        if (ValueEquals(live, liveKind, v.DefaultValue, v.Kind)) return 0;
        for (int i = 0; i < v.OtherDefaults.Count; i++)
            if (ValueEquals(live, liveKind, v.OtherDefaults[i], v.Kind)) return i + 1;
        return null;
    }

    /// <summary>
    /// The value Revert writes (null = delete) for a remembered <see cref="DefaultChoice"/>.
    /// Nothing remembered, or a choice this spec does not have, falls back to DefaultValue; so a
    /// tampered store can only pick among the spec's own defaults.
    /// </summary>
    internal static object? RevertValue(RegistryValueSpec v, int? choice) => choice switch
    {
        AbsentChoice => null,
        int n when n >= 1 && n <= v.OtherDefaults.Count => v.OtherDefaults[n - 1],
        _ => v.DefaultValue,
    };

    // Where Apply notes which default a value had, beside the hive it belongs to. HKLM's copy
    // is writable only by administrators, the same rights the HKLM tweaks themselves need.
    private static (RegistryKey Root, string SubKey)? PriorDefaultStore(RegistryHive2 hive) => hive switch
    {
        RegistryHive2.LocalMachine => (Registry.LocalMachine, @"SOFTWARE\PowerX\TweakDefaults"),
        RegistryHive2.CurrentUser => (Registry.CurrentUser, @"Software\PowerX\TweakDefaults"),
        _ => null,
    };

    internal static string PriorDefaultName(RegistryValueSpec v) => v.SubKey + "\\" + v.Name;

    private static int? ReadPriorDefault(RegistryValueSpec v)
    {
        if (v.OtherDefaults.Count == 0 || PriorDefaultStore(v.Hive) is not { } store) return null;
        try
        {
            using var key = store.Root.OpenSubKey(store.SubKey);
            return key?.GetValue(PriorDefaultName(v)) is int choice ? choice : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Remembers (or, with null, forgets) a spec's prior default. Best effort: the
    /// tweak itself already succeeded, and without the note Revert writes DefaultValue.</summary>
    private static void StorePriorDefault(RegistryValueSpec v, int? choice)
    {
        if (PriorDefaultStore(v.Hive) is not { } store) return;
        try
        {
            if (choice is null)
            {
                using var existing = store.Root.OpenSubKey(store.SubKey, writable: true);
                existing?.DeleteValue(PriorDefaultName(v), throwOnMissingValue: false);
                return;
            }
            using var key = store.Root.CreateSubKey(store.SubKey, writable: true);
            key.SetValue(PriorDefaultName(v), choice.Value, RegistryValueKind.DWord);
        }
        catch (Exception) { /* see summary */ }
    }

    private static bool ExactValueEquals(object? left, object? right) => (left, right) switch
    {
        (byte[] a, byte[] b) => a.AsSpan().SequenceEqual(b),
        (string[] a, string[] b) => a.SequenceEqual(b, StringComparer.Ordinal),
        _ => Equals(left, right),
    };

    private sealed record CapturedValue(
        RegistryValueSpec Spec,
        bool KeyExisted,
        bool ValueExisted,
        object? Value,
        RegistryValueKind? Kind);

    private sealed record WriteSnapshot(CapturedValue Original, ExpectedValue Expected, bool Attempted);
    private sealed record ExpectedValue(bool KeyAbsent, bool ValueExists, object? Value, RegistryValueKind? Kind);

    private static (object? Value, RegistryValueKind Kind) ReadValue(RegistryValueSpec v)
    {
        try
        {
            using var root = OpenRoot(v.Hive);
            using var key = root.OpenSubKey(v.SubKey);
            // Unexpanded, so a REG_EXPAND_SZ compares as written, not as this account expands it.
            object? value = key?.GetValue(v.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return value is null ? (null, RegistryValueKind.Unknown) : (value, key!.GetValueKind(v.Name));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            // The key exists but we cannot read it — almost always missing elevation. Do NOT
            // report this as "Default"; let it surface as Unknown so the UI can say why.
            throw new InvalidOperationException(
                $"Could not read {v.Hive}\\{v.SubKey}\\{v.Name}: {ex.Message} Elevation may be required.", ex);
        }
        catch (Exception)
        {
            // Any other unexpected failure: treat the value as absent rather than crash detection.
            return (null, RegistryValueKind.Unknown);
        }
    }

    private static RegistryKey OpenRoot(RegistryHive2 hive) => hive switch
    {
        RegistryHive2.CurrentUser => Registry.CurrentUser,
        RegistryHive2.LocalMachine => Registry.LocalMachine,
        RegistryHive2.ClassesRoot => Registry.ClassesRoot,
        RegistryHive2.Users => Registry.Users,
        _ => throw new ArgumentOutOfRangeException(nameof(hive)),
    };

    /// <summary>
    /// Whether a live value is the one a spec expects. The kind matters: Windows reads a DWORD
    /// policy as a DWORD, so a REG_SZ "0" written by another tool is not the DWORD 0 and must not
    /// show as Applied. REG_SZ and REG_EXPAND_SZ count as the same kind. Binary and multi-string
    /// values compare by content; text compares without regard to case, as Windows reads it.
    /// </summary>
    internal static bool ValueEquals(object? live, RegistryValueKind liveKind, object? expected, RegistryValueKind expectedKind)
    {
        if (live is null || expected is null) return live is null && expected is null;
        if (!SameKind(liveKind, expectedKind)) return false;
        switch (expectedKind)
        {
            case RegistryValueKind.DWord:
                return AsUInt32(live) is { } l32 && AsUInt32(expected) is { } e32 && l32 == e32;
            case RegistryValueKind.QWord:
                return AsUInt64(live) is { } l64 && AsUInt64(expected) is { } e64 && l64 == e64;
            case RegistryValueKind.String or RegistryValueKind.ExpandString:
                return live is string ls && expected is string es && string.Equals(ls, es, StringComparison.OrdinalIgnoreCase);
            case RegistryValueKind.MultiString:
                return live is string[] lm && expected is string[] em && lm.SequenceEqual(em, StringComparer.OrdinalIgnoreCase);
            case RegistryValueKind.Binary:
                return live is byte[] lb && expected is byte[] eb && lb.AsSpan().SequenceEqual(eb);
            default:
                return ExactValueEquals(live, expected);
        }
    }

    private static bool SameKind(RegistryValueKind a, RegistryValueKind b) =>
        a == b || (IsText(a) && IsText(b));

    private static bool IsText(RegistryValueKind k) => k is RegistryValueKind.String or RegistryValueKind.ExpandString;

    // A DWORD reads back as int; a spec may give it as int or uint (e.g. 0xFFFFFFFF).
    private static uint? AsUInt32(object value) => value switch
    {
        int i => unchecked((uint)i),
        uint u => u,
        long l when l is >= int.MinValue and <= uint.MaxValue => unchecked((uint)l),
        _ => null,
    };

    private static ulong? AsUInt64(object value) => value switch
    {
        long l => unchecked((ulong)l),
        ulong u => u,
        int i => unchecked((ulong)(long)i),
        uint u => u,
        _ => null,
    };
}
