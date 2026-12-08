using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Win32;
using PowerX.Core.Debloat;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// Structural invariants of the built-in tweak, profile and debloat catalogs. Everything here is
/// pure data inspection (no registry reads), so it runs on any OS.
/// </summary>
public class TweakCatalogInvariantTests
{
    private static readonly IReadOnlyList<TweakDefinition> Catalog = TweakCatalog.Default;

    internal static IReadOnlyList<RegistryValueSpec> Specs(TweakDefinition t) =>
        t.Operation is RegistryTweakOperation
            ? (RegistryValueSpec[])typeof(RegistryTweakOperation)
                .GetField("_values", BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetValue(t.Operation)!
            : [];

    [Fact]
    public void Ids_are_stable_namespaced_lowercase_identifiers()
    {
        // Ids are persisted in change-history.jsonl and in exported setup files; a stray space or
        // capital letter would make an old record or bundle silently stop resolving.
        var pattern = new Regex(@"^[a-z0-9]+(\.[a-z0-9]+(-[a-z0-9]+)*)+$");
        Catalog.Should().OnlyContain(t => pattern.IsMatch(t.Id), "every id looks like 'area.some-change'");
    }

    [Fact]
    public void Names_are_unique_so_the_ui_and_history_can_tell_tweaks_apart()
        => Catalog.Select(t => t.Name.Trim().ToLowerInvariant()).Should().OnlyHaveUniqueItems();

    [Fact]
    public void Every_tweak_has_an_operation_and_a_category()
    {
        Catalog.Should().OnlyContain(t => t.Operation != null);
        Catalog.Should().OnlyContain(t => !string.IsNullOrWhiteSpace(t.Category) && !string.IsNullOrWhiteSpace(t.Name));
    }

    [Fact]
    public void Build_ranges_are_not_inverted_or_negative()
    {
        foreach (var t in Catalog)
        {
            t.MinBuild.Should().BeGreaterThanOrEqualTo(0, t.Id);
            t.MaxBuild.Should().BeGreaterThanOrEqualTo(0, t.Id);
            if (t.MinBuild > 0 && t.MaxBuild > 0) t.MinBuild.Should().BeLessThanOrEqualTo(t.MaxBuild, t.Id);
        }
    }

    [Fact]
    public void Recommended_tweaks_are_low_or_moderate_risk()
        => Catalog.Where(t => t.Recommended)
            .Should().OnlyContain(t => t.Risk == TweakRisk.Low || t.Risk == TweakRisk.Moderate);

    [Fact]
    public void Incompatibilities_and_dependencies_point_at_other_existing_tweaks()
    {
        var ids = Catalog.Select(t => t.Id).ToHashSet();
        foreach (var t in Catalog)
        {
            foreach (var other in t.Incompatibilities.Concat(t.Dependencies))
            {
                ids.Should().Contain(other, $"'{t.Id}' references '{other}'");
                other.Should().NotBe(t.Id, $"'{t.Id}' must not reference itself");
            }
        }
    }

    [Fact]
    public void Evidence_links_are_absolute_https_urls()
    {
        foreach (var t in Catalog)
            foreach (var e in t.Sources)
            {
                e.Summary.Should().NotBeNullOrWhiteSpace(t.Id);
                if (e.Url is null) continue;
                Uri.TryCreate(e.Url, UriKind.Absolute, out var uri).Should().BeTrue($"{t.Id}: {e.Url}");
                uri!.Scheme.Should().Be("https", $"{t.Id}: {e.Url}");
            }
    }

    [Fact]
    public void Every_registry_value_has_a_real_undo()
    {
        // A spec whose applied value equals its default cannot be told apart from "not applied",
        // and reverting it changes nothing: the tweak would have no working undo.
        foreach (var t in Catalog)
        {
            var specs = Specs(t);
            if (t.Operation is RegistryTweakOperation) specs.Should().NotBeEmpty(t.Id);
            foreach (var s in specs)
            {
                if (s.DeleteKeyTreeOnRevert) continue; // undo removes the key itself
                Equals(s.AppliedValue, s.DefaultValue).Should().BeFalse($"{t.Id}: {s.SubKey}\\{s.Name}");
            }
        }
    }

    [Fact]
    public void Registry_values_match_their_declared_kind()
    {
        static bool Fits(RegistryValueKind kind, object? v) => v is null || kind switch
        {
            RegistryValueKind.DWord => v is int or uint,
            RegistryValueKind.QWord => v is long or ulong,
            RegistryValueKind.String or RegistryValueKind.ExpandString => v is string,
            RegistryValueKind.MultiString => v is string[],
            RegistryValueKind.Binary => v is byte[],
            _ => false,
        };

        foreach (var t in Catalog)
            foreach (var s in Specs(t))
            {
                Fits(s.Kind, s.AppliedValue).Should().BeTrue($"{t.Id}: applied value of {s.Name} is a {s.Kind}");
                Fits(s.Kind, s.DefaultValue).Should().BeTrue($"{t.Id}: default value of {s.Name} is a {s.Kind}");
                s.SubKey.Should().NotBeNullOrWhiteSpace(t.Id);
                s.SubKey.Should().NotStartWith(@"\", t.Id).And.NotEndWith(@"\", t.Id);
                s.SubKey.Should().NotStartWithEquivalentOf("HKEY_", t.Id);
            }
    }

    [Fact]
    public void A_tweak_does_not_list_the_same_registry_value_twice()
    {
        foreach (var t in Catalog)
            Specs(t).Select(s => (s.Hive, Key: s.SubKey.ToLowerInvariant(), Name: s.Name.ToLowerInvariant()))
                .Should().OnlyHaveUniqueItems(t.Id);
    }

    [Fact]
    public void Two_tweaks_never_fight_over_one_registry_value_unless_marked_incompatible()
    {
        // If tweak A sets X=1 and tweak B sets X=2, applying both leaves one of them "Custom",
        // and reverting one silently undoes the other. That pair must be declared incompatible.
        var owners = Catalog
            .SelectMany(t => Specs(t).Select(s => (Tweak: t, Spec: s)))
            .GroupBy(x => (x.Spec.Hive, Key: x.Spec.SubKey.ToLowerInvariant(), Name: x.Spec.Name.ToLowerInvariant()));

        foreach (var g in owners.Where(g => g.Count() > 1))
        {
            var list = g.ToList();
            for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    var (a, sa) = list[i];
                    var (b, sb) = list[j];
                    bool sameTarget = Equals(sa.AppliedValue, sb.AppliedValue) && Equals(sa.DefaultValue, sb.DefaultValue);
                    bool declared = a.Incompatibilities.Contains(b.Id) || b.Incompatibilities.Contains(a.Id);
                    (sameTarget || declared).Should().BeTrue(
                        $"'{a.Id}' and '{b.Id}' both own {g.Key.Key}\\{g.Key.Name} with different values");
                }
        }
    }

    [Fact]
    public void The_feature_update_pin_writes_hklm_and_so_needs_administrator()
        => Catalog.Where(t => t.Operation is TargetReleaseOperation)
            .Should().NotBeEmpty().And.OnlyContain(t => t.Privilege == PrivilegeLevel.Administrator);

    [Fact]
    public void Destructive_and_security_tradeoff_tweaks_are_never_recommended()
        => Catalog.Where(t => t.Risk is TweakRisk.Destructive or TweakRisk.SecurityTradeoff)
            .Should().OnlyContain(t => !t.Recommended);
}

public class TweakDefinitionBuildRangeTests
{
    private static TweakDefinition Def(int min, int max) => new()
    {
        Id = "t.x", Name = "x", Category = "c", WhatItDoes = "a", WhyYouMightWant = "b", Downside = "c",
        Risk = TweakRisk.Low, MinBuild = min, MaxBuild = max, Operation = new NoopOperation(),
    };

    [Theory]
    [InlineData(0, 0, 1, true)]
    [InlineData(0, 0, int.MaxValue, true)]
    [InlineData(22000, 0, 21999, false)]
    [InlineData(22000, 0, 22000, true)]     // inclusive lower bound
    [InlineData(0, 19045, 19045, true)]     // inclusive upper bound
    [InlineData(0, 19045, 19046, false)]
    [InlineData(22000, 22631, 22621, true)]
    [InlineData(22000, 22631, 26100, false)]
    public void SupportsBuild_treats_zero_as_unbounded_and_bounds_as_inclusive(int min, int max, int build, bool expected)
        => Def(min, max).SupportsBuild(build).Should().Be(expected);

    internal sealed class NoopOperation : ITweakOperation
    {
        public TweakState Detect(TweakContext c) => TweakState.Default;
        public TweakOutcome Apply(TweakContext c) => TweakOutcome.Ok(TweakState.Applied);
        public TweakOutcome Revert(TweakContext c) => TweakOutcome.Ok(TweakState.Default);
        public bool Verify(TweakContext c) => true;
    }
}

public class ProfileInvariantTests
{
    [Fact]
    public void No_profile_lists_a_tweak_twice()
    {
        foreach (var p in Profiles.All)
            p.TweakIds.Should().OnlyHaveUniqueItems(p.Id);
    }

    [Fact]
    public void Every_profile_has_a_name_and_description_and_only_restore_is_empty()
    {
        foreach (var p in Profiles.All)
        {
            p.Name.Should().NotBeNullOrWhiteSpace(p.Id);
            p.Description.Should().NotBeNullOrWhiteSpace(p.Id);
            if (p.Tone == ProfileTone.Restore) p.TweakIds.Should().BeEmpty(p.Id);
            else p.TweakIds.Should().NotBeEmpty(p.Id);
        }
        Profiles.All.Should().ContainSingle(p => p.Tone == ProfileTone.Restore);
    }

    [Fact]
    public void Get_finds_every_profile_by_id_and_returns_null_otherwise()
    {
        foreach (var p in Profiles.All) Profiles.Get(p.Id).Should().BeSameAs(p);
        Profiles.Get("does-not-exist").Should().BeNull();
        Profiles.Get("").Should().BeNull();
    }

    [Fact]
    public void A_profile_never_contains_two_tweaks_declared_incompatible()
    {
        var catalog = TweakCatalog.Default.ToDictionary(t => t.Id);
        foreach (var p in Profiles.All)
        {
            var set = p.TweakIds.ToHashSet();
            foreach (var id in p.TweakIds.Where(catalog.ContainsKey))
                catalog[id].Incompatibilities.Should().NotIntersectWith(set, $"profile '{p.Id}', tweak '{id}'");
        }
    }

    [Fact]
    public void A_profile_includes_the_dependencies_of_its_tweaks()
    {
        var catalog = TweakCatalog.Default.ToDictionary(t => t.Id);
        foreach (var p in Profiles.All)
            foreach (var id in p.TweakIds.Where(catalog.ContainsKey))
                foreach (var dep in catalog[id].Dependencies)
                    p.TweakIds.Should().Contain(dep, $"profile '{p.Id}', tweak '{id}' depends on it");
    }

    [Fact]
    public void The_conservative_profile_only_holds_low_or_moderate_risk_tweaks()
    {
        var catalog = TweakCatalog.Default.ToDictionary(t => t.Id);
        foreach (var p in Profiles.All.Where(p => p.Tone == ProfileTone.Conservative))
            foreach (var id in p.TweakIds)
                catalog[id].Risk.Should().BeOneOf([TweakRisk.Low, TweakRisk.Moderate], $"profile '{p.Id}', tweak '{id}'");
    }
}

public class DebloatCatalogInvariantTests
{
    // A PackageFamilyName is "<Name>_<PublisherId>"; Name allows letters, digits, '.' and '-'.
    // A match fragment is a prefix of that, optionally including the '_' + publisher hash.
    private static readonly Regex FragmentPattern = new(@"^[A-Za-z0-9][A-Za-z0-9.\-]*[A-Za-z0-9](_[a-z0-9]{13})?$");

    [Fact]
    public void Every_match_key_is_a_valid_package_family_name_fragment()
        => DebloatCatalog.Entries.Select(e => e.FamilyNameContains)
            .Should().OnlyContain(k => FragmentPattern.IsMatch(k));

    [Fact]
    public void Match_keys_are_long_enough_not_to_hit_unrelated_packages()
        => DebloatCatalog.Entries.Should().OnlyContain(e => e.FamilyNameContains.Length >= 5);

    [Fact]
    public void Entries_sharing_a_display_name_are_aliases_with_the_same_stance()
    {
        // One app can ship under more than one package name (e.g. PC Manager); those entries must
        // agree, or the same app would be shown with two different removal recommendations.
        foreach (var g in DebloatCatalog.Entries.GroupBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            g.Select(e => (e.Class, e.Restore, e.Category)).Distinct().Should().ContainSingle(g.Key);
    }

    [Fact]
    public void Every_entry_is_found_by_its_own_key_in_any_case()
    {
        foreach (var e in DebloatCatalog.Entries)
        {
            string family = e.FamilyNameContains + "_8wekyb3d8bbwe";
            DebloatCatalog.Match(family).Should().BeSameAs(e, family);
            DebloatCatalog.Match(family.ToUpperInvariant()).Should().BeSameAs(e, family);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("Contoso.SomeUnrelatedApp_1234567890abc")]
    [InlineData("Microsoft")]
    public void Unknown_packages_do_not_match(string family)
        => DebloatCatalog.Match(family).Should().BeNull();

    [Fact]
    public void Platform_components_are_never_recommended_for_removal()
    {
        DebloatCatalog.Entries.Where(e => e.Category == "System")
            .Should().OnlyContain(e => e.Class == RemovalClass.KeepSystem || e.Class == RemovalClass.Advanced);
        // Something hard to get back is never pushed as a routine removal.
        DebloatCatalog.Entries.Where(e => e.Restore == RestoreDifficulty.Difficult)
            .Should().OnlyContain(e => e.Class != RemovalClass.RecommendedRemovable);
    }

    [Theory]
    [InlineData("Microsoft.WindowsStore_8wekyb3d8bbwe")]
    [InlineData("Microsoft.SecHealthUI_8wekyb3d8bbwe")]
    [InlineData("Microsoft.DesktopAppInstaller_8wekyb3d8bbwe")]
    [InlineData("Microsoft.VCLibs.140.00_8wekyb3d8bbwe")]
    [InlineData("Microsoft.UI.Xaml.2.8_8wekyb3d8bbwe")]
    public void Shell_and_runtime_packages_resolve_to_keep_system(string family)
        => DebloatCatalog.Match(family)!.Class.Should().Be(RemovalClass.KeepSystem);
}
