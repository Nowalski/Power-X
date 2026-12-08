using System.Text.Json;
using FluentAssertions;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>The change-history record format and the aggregate result of a transaction.</summary>
public class ChangeRecordJournalTests
{
    private static ChangeRecord Rec(string id = "a.b", ChangeAction action = ChangeAction.Apply,
        bool ok = true, string prev = "Default", string result = "Applied") => new()
    {
        TweakId = id, TweakName = id, Action = action, Success = ok,
        PreviousState = prev, ResultingState = result,
        Timestamp = new DateTimeOffset(2026, 3, 1, 12, 30, 0, TimeSpan.FromHours(2)),
        SessionId = "abcd1234", WindowsBuild = 26100, Message = "line \"one\"\nline two",
    };

    [Fact]
    public void A_record_round_trips_through_one_json_line()
    {
        // ChangeLog writes one record per line with default System.Text.Json options.
        var r = Rec();
        string json = JsonSerializer.Serialize(r);
        json.Should().NotContain("\n").And.NotContain("\r");
        JsonSerializer.Deserialize<ChangeRecord>(json).Should().Be(r);
    }

    [Fact]
    public void A_record_written_by_an_older_build_without_optional_fields_still_reads()
    {
        const string old = """{"TweakId":"x.y","TweakName":"X","Action":1,"PreviousState":"Applied","ResultingState":"Default","Success":true,"Timestamp":"2025-01-02T03:04:05+00:00"}""";
        var r = JsonSerializer.Deserialize<ChangeRecord>(old)!;
        r.Action.Should().Be(ChangeAction.Revert);
        r.SessionId.Should().BeNull();
        r.Message.Should().BeNull();
        r.WindowsBuild.Should().Be(0);
        r.Timestamp.Should().Be(new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero));
    }

    [Fact]
    public void A_line_missing_a_required_field_is_rejected_not_half_read()
    {
        // ChangeLog.ReadAll relies on this throwing JsonException so it can skip the line.
        var act = () => JsonSerializer.Deserialize<ChangeRecord>("""{"TweakName":"X","Action":0}""");
        act.Should().Throw<JsonException>();
    }

    [Fact]
    public void Transaction_counts_split_changes_noops_and_failures()
    {
        var result = new TransactionResult(
        [
            Rec("changed"),
            Rec("noop", prev: "Applied", result: "Applied"),
            Rec("failed", ok: false, result: "Unknown"),
            Rec("failed-noop", ok: false, prev: "Default", result: "Default"),
        ], new RestartScopeSummary(false, false, false, false));

        result.Succeeded.Should().Be(1);
        result.AlreadyConfigured.Should().Be(1);
        result.Failed.Should().Be(2);
        result.Restart.Any.Should().BeFalse();
    }

    [Theory]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    [InlineData(false, false, false, true)]
    public void Any_restart_flag_means_a_restart_is_needed(bool app, bool explorer, bool signOut, bool reboot)
        => new RestartScopeSummary(app, explorer, signOut, reboot).Any.Should().BeTrue();

    [Fact]
    public void Every_restart_label_combination_lists_each_flag_once_in_a_fixed_order()
    {
        var all = RestartScope.Application | RestartScope.Explorer | RestartScope.SignOut | RestartScope.Reboot;
        all.Label().Should().Be("app restart, Explorer restart, sign-out, reboot");
        // The sentence names the strongest requirement only.
        all.Sentence().Should().Contain("restart the PC");
        (RestartScope.Explorer | RestartScope.SignOut).Sentence().Should().Contain("sign out");
        RestartScope.None.Sentence().Should().BeEmpty();
    }
}

/// <summary>
/// TweakEngine decisions that do not touch the registry: a fake operation plus an explicit
/// TweakContext (TweakContext.Detect() calls a Windows API). Dry runs never write history.
/// </summary>
public class TweakEngineLogicTests
{
    private sealed class FakeOperation(TweakState initial) : ITweakOperation
    {
        public TweakState State = initial;
        public int Applies, Reverts;
        public TweakState Detect(TweakContext c) => State;
        public TweakOutcome Apply(TweakContext c) { Applies++; return TweakOutcome.Ok(TweakState.Applied); }
        public TweakOutcome Revert(TweakContext c) { Reverts++; return TweakOutcome.Ok(TweakState.Default); }
        public bool Verify(TweakContext c) => true;
    }

    private static TweakDefinition Def(string id, ITweakOperation op, RestartScope restart = RestartScope.None,
        PrivilegeLevel privilege = PrivilegeLevel.User, int minBuild = 0, string[]? tags = null) => new()
    {
        Id = id, Name = "Name of " + id, Category = "Test", Tags = tags ?? [],
        WhatItDoes = "a", WhyYouMightWant = "b", Downside = "c", Risk = TweakRisk.Low,
        Restart = restart, Privilege = privilege, MinBuild = minBuild, Operation = op,
    };

    private static readonly TweakContext DryUser = new(WindowsBuild: 26100, IsElevated: false, DryRun: true);

    private static TweakEngine Engine(params TweakDefinition[] defs) =>
        new(defs, new ChangeLog(Path.Combine(Path.GetTempPath(), $"px-engine-{Guid.NewGuid():N}", "h.jsonl")));

    [Fact]
    public void An_admin_tweak_is_refused_without_elevation_and_the_operation_is_not_called()
    {
        var op = new FakeOperation(TweakState.Default);
        var engine = Engine(Def("t.admin", op, privilege: PrivilegeLevel.Administrator));
        var rec = engine.Execute("t.admin", ChangeAction.Apply, DryUser with { DryRun = false });

        // The log write may or may not work on this OS; what matters is that it failed and did nothing.
        rec.Success.Should().BeFalse();
        rec.Message.Should().Contain("administrator");
        op.Applies.Should().Be(0);
        rec.ResultingState.Should().Be(nameof(TweakState.Default), "nothing was attempted, so the state is what it was");
    }

    [Fact]
    public void A_dry_run_may_preview_an_admin_tweak_without_elevation()
    {
        var op = new FakeOperation(TweakState.Default);
        var engine = Engine(Def("t.admin", op, privilege: PrivilegeLevel.Administrator));
        var rec = engine.Execute("t.admin", ChangeAction.Apply, DryUser);
        rec.Success.Should().BeTrue();
        rec.ResultingState.Should().Be(nameof(TweakState.Applied));
    }

    [Fact]
    public void A_build_outside_the_range_is_refused_before_the_operation_runs()
    {
        var op = new FakeOperation(TweakState.Default);
        var engine = Engine(Def("t.new", op, minBuild: 30000));
        var rec = engine.Execute("t.new", ChangeAction.Apply, DryUser);
        rec.Success.Should().BeFalse();
        rec.Message.Should().Contain("26100");
        op.Applies.Should().Be(0);
        engine.GetStatus("t.new", DryUser).State.Should().Be(TweakState.NotApplicable);
    }

    [Fact]
    public void ApplyMany_skips_unknown_ids_and_only_collects_restarts_for_tweaks_that_changed()
    {
        var engine = Engine(
            Def("t.changes", new FakeOperation(TweakState.Default), RestartScope.Explorer),
            Def("t.already", new FakeOperation(TweakState.Applied) , RestartScope.Reboot),
            Def("t.signout", new FakeOperation(TweakState.Default), RestartScope.SignOut));

        // FakeOperation.Apply always says "Applied"; for t.already that is a no-op (Applied -> Applied).
        var result = engine.ApplyMany(["t.changes", "does.not-exist", "t.already", "t.signout"], ChangeAction.Apply, DryUser);

        result.Records.Select(r => r.TweakId).Should().Equal("t.changes", "t.already", "t.signout");
        result.Restart.Explorer.Should().BeTrue();
        result.Restart.SignOut.Should().BeTrue();
        result.Restart.Reboot.Should().BeFalse("t.already did not change");
        result.Restart.Application.Should().BeFalse();
        result.Succeeded.Should().Be(2);
        result.AlreadyConfigured.Should().Be(1);
    }

    [Fact]
    public void Search_matches_id_name_and_tags_case_insensitively()
    {
        var engine = Engine(
            Def("explorer.thing", new FakeOperation(TweakState.Default)),
            Def("privacy.other", new FakeOperation(TweakState.Default), tags: ["Telemetry"]));

        engine.Search("EXPLORER").Select(t => t.Id).Should().Equal("explorer.thing");
        engine.Search("telemetry").Select(t => t.Id).Should().Equal("privacy.other");
        engine.Search("name of privacy").Select(t => t.Id).Should().Equal("privacy.other");
        engine.Search("nothing-like-this").Should().BeEmpty();
        engine.Find("explorer.thing").Should().NotBeNull();
        engine.Find("EXPLORER.THING").Should().BeNull("ids are exact");
    }

    [Fact]
    public void Duplicate_ids_in_a_catalog_are_rejected_at_construction()
    {
        var act = () => Engine(Def("t.dup", new FakeOperation(TweakState.Default)), Def("t.dup", new FakeOperation(TweakState.Default)));
        act.Should().Throw<ArgumentException>();
    }
}

/// <summary>
/// RevertableChanges reads change-history.jsonl. The file is written directly here (the append
/// path guards against junctions with Windows-only calls), so the read logic is tested on its own.
/// </summary>
public class RevertableChangesTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"px-revertable-{Guid.NewGuid():N}");
    private string LogPath => Path.Combine(_dir, "change-history.jsonl");

    public RevertableChangesTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static int _tick;

    private static ChangeRecord Rec(string id, ChangeAction a, bool ok, string prev, string result) => new()
    {
        TweakId = id, TweakName = id, Action = a, Success = ok,
        PreviousState = prev, ResultingState = result,
        Timestamp = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddMinutes(Interlocked.Increment(ref _tick)),
    };

    private ChangeLog Write(params ChangeRecord[] records)
    {
        File.WriteAllLines(LogPath, records.Select(r => JsonSerializer.Serialize(r)));
        return new ChangeLog(LogPath);
    }

    [Fact]
    public void Corrupt_and_blank_lines_are_skipped_not_fatal()
    {
        File.WriteAllLines(LogPath,
        [
            JsonSerializer.Serialize(Rec("a.one", ChangeAction.Apply, true, "Default", "Applied")),
            "",
            "{ this is not json",
            """{"TweakName":"missing required fields"}""",
            JsonSerializer.Serialize(Rec("b.two", ChangeAction.Apply, true, "Default", "Applied")),
        ]);
        new ChangeLog(LogPath).ReadAll().Select(r => r.TweakId).Should().Equal("a.one", "b.two");
    }

    [Fact]
    public void A_missing_history_file_reads_as_empty()
        => new ChangeLog(LogPath).RevertableChanges().Should().BeEmpty();

    [Fact]
    public void A_later_no_op_apply_keeps_the_tweak_revertable()
    {
        var log = Write(
            Rec("a.tweak", ChangeAction.Apply, true, "Default", "Applied"),
            Rec("a.tweak", ChangeAction.Apply, true, "Applied", "Applied"));
        log.RevertableChanges().Select(r => r.TweakId).Should().Equal("a.tweak");
    }

    [Fact]
    public void Re_applying_after_a_revert_makes_it_revertable_again()
    {
        var log = Write(
            Rec("a.tweak", ChangeAction.Apply, true, "Default", "Applied"),
            Rec("a.tweak", ChangeAction.Revert, true, "Applied", "Default"),
            Rec("a.tweak", ChangeAction.Apply, true, "Default", "Applied"));
        log.RevertableChanges().Should().ContainSingle(r => r.TweakId == "a.tweak");
    }

    [Fact]
    public void A_failed_revert_does_not_hide_a_tweak_that_is_still_applied()
    {
        // ChangeLog.RevertableChanges documents "the most recent *successful* change" per tweak.
        // A revert that failed (e.g. not elevated) left the tweak Applied, so "undo compatible
        // changes" must still offer it.
        var log = Write(
            Rec("a.tweak", ChangeAction.Apply, true, "Default", "Applied"),
            Rec("a.tweak", ChangeAction.Revert, false, "Applied", "Applied"));
        log.RevertableChanges().Select(r => r.TweakId).Should().Equal("a.tweak");
    }

    [Fact]
    public void A_failed_re_apply_does_not_hide_an_earlier_successful_apply()
    {
        var log = Write(
            Rec("a.tweak", ChangeAction.Apply, true, "Default", "Applied"),
            Rec("a.tweak", ChangeAction.Apply, false, "Applied", "Unknown"));
        log.RevertableChanges().Select(r => r.TweakId).Should().Equal("a.tweak");
    }
}
