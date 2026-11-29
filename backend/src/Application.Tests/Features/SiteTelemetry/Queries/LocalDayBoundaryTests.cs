using Application.Features.SiteTelemetry.Queries.GetSiteFunnel;
using FluentAssertions;
using System;
using Xunit;

namespace Application.Tests.Features.SiteTelemetry.Queries;

/// <summary>
/// The funnel's day-boundary math, proven with a zone BUILT IN CODE.
///
/// The interesting case is a DST rule whose start is AT MIDNIGHT (like `America/Havana`): `00:00`
/// local of the transition day does not exist, so a strict `ConvertTimeToUtc` would throw. Building
/// the zone with <see cref="TimeZoneInfo.CreateCustomTimeZone"/> and a fixed-date adjustment rule
/// makes THIS proof deterministic: no tzdata, no ICU, no IANA id, no host dependency.
///
/// Scope, stated plainly because it was claimed wrongly before: these tests pin the boundary MATH,
/// at HELPER level only. They are NOT a like-for-like replacement for the deleted
/// `Handle_WithHavanaTimeZone_HandlesTheDstStartDay`, which drove the same rule through
/// `GetSiteFunnelQueryHandler.Handle` end to end. That end-to-end route is no longer covered: the
/// handler takes a zone id, so exercising a custom zone through `Handle` would need an IANA id and
/// therefore the host's tzdata — the exact dependency these tests exist to avoid.
///
/// Contract pinned here:
///   1. The result is the local midnight minus that day's UTC offset, with <c>DateTimeKind.Utc</c>.
///   2. An invalid local time (midnight skipped by the DST jump) does NOT throw.
///   3. The transition day is 23 hours long, because each boundary is the NEXT day's own start.
///   4. An ambiguous local time (midnight repeated at the DST end) resolves with the STANDARD offset.
/// </summary>
public class LocalDayBoundaryTests
{
    /// <summary>
    /// UTC-05:00 standard, UTC-04:00 daylight, DST starting at 00:00 on Mar 8 and ending at 00:00 on
    /// Nov 1 — the Havana-shaped rule. Fixed-date rules (not floating) keep 2026-03-08 the transition
    /// day for every year the rule covers, so the assertions below are stable.
    /// </summary>
    private static TimeZoneInfo MidnightDstZone()
    {
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            dateStart: new DateTime(2020, 1, 1),
            dateEnd: new DateTime(2030, 12, 31),
            daylightDelta: TimeSpan.FromHours(1),
            daylightTransitionStart: TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, 0, 0, 0), month: 3, day: 8),
            daylightTransitionEnd: TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, 0, 0, 0), month: 11, day: 1));

        return TimeZoneInfo.CreateCustomTimeZone(
            "Test/MidnightDST",
            TimeSpan.FromHours(-5),
            "Test (UTC-05:00) with DST at midnight",
            "Test Standard Time",
            "Test Daylight Time",
            new[] { rule });
    }

    [Fact]
    public void StartUtc_OnTheDstStartDay_ResolvesTheNonexistentMidnightWithoutThrowing()
    {
        DateTime start = LocalDayBoundary.StartUtc(new DateOnly(2026, 3, 8), MidnightDstZone());

        start.Should().Be(new DateTime(2026, 3, 8, 5, 0, 0, DateTimeKind.Utc),
            "00:00 local does not exist that day, so the offset before the jump (UTC-05:00) applies");
        start.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void StartUtc_AcrossTheDstStartDay_MakesThatDay23HoursLong()
    {
        TimeZoneInfo zone = MidnightDstZone();

        DateTime transitionStart = LocalDayBoundary.StartUtc(new DateOnly(2026, 3, 8), zone);
        DateTime nextStart = LocalDayBoundary.StartUtc(new DateOnly(2026, 3, 9), zone);

        nextStart.Should().Be(new DateTime(2026, 3, 9, 4, 0, 0, DateTimeKind.Utc),
            "the day after the jump is on daylight time (UTC-04:00)");
        (nextStart - transitionStart).Should().Be(TimeSpan.FromHours(23),
            "each bucket ends at the NEXT day's own start, so the transition day loses one hour");
    }

    [Fact]
    public void StartUtc_OnAnOrdinaryStandardTimeDay_UsesTheStandardOffset()
    {
        DateTime start = LocalDayBoundary.StartUtc(new DateOnly(2026, 3, 7), MidnightDstZone());

        start.Should().Be(new DateTime(2026, 3, 7, 5, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void StartUtc_OnAnOrdinaryDaylightTimeDay_UsesTheDaylightOffset()
    {
        DateTime start = LocalDayBoundary.StartUtc(new DateOnly(2026, 6, 15), MidnightDstZone());

        start.Should().Be(new DateTime(2026, 6, 15, 4, 0, 0, DateTimeKind.Utc));
    }

    /// <summary>
    /// UTC-05:00 standard, UTC-04:00 daylight, DST ENDING at 01:00 local on Nov 1: the clocks go back
    /// from 01:00 to 00:00, so 00:00-01:00 local happens TWICE that day and 00:00 itself is ambiguous.
    /// Built the same way as <see cref="MidnightDstZone"/> — code only, no tzdata, no IANA id. The DST
    /// start is at 02:00 on purpose so it cannot interfere with the ambiguity of Nov 1.
    /// </summary>
    private static TimeZoneInfo AmbiguousMidnightZone()
    {
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            dateStart: new DateTime(2020, 1, 1),
            dateEnd: new DateTime(2030, 12, 31),
            daylightDelta: TimeSpan.FromHours(1),
            daylightTransitionStart: TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, 2, 0, 0), month: 3, day: 8),
            daylightTransitionEnd: TimeZoneInfo.TransitionTime.CreateFixedDateRule(
                new DateTime(1, 1, 1, 1, 0, 0), month: 11, day: 1));

        return TimeZoneInfo.CreateCustomTimeZone(
            "Test/AmbiguousMidnight",
            TimeSpan.FromHours(-5),
            "Test (UTC-05:00) with DST ending at 01:00",
            "Test Ambiguous Standard Time",
            "Test Ambiguous Daylight Time",
            new[] { rule });
    }

    /// <summary>
    /// The AMBIGUOUS branch, which the midnight-start rule never exercises: at the DST END 00:00 local
    /// exists twice, once on daylight time (UTC-04:00) and once on standard time (UTC-05:00). The
    /// documented behavior is the one the helper relies on — <see cref="TimeZoneInfo.GetUtcOffset(DateTime)"/>
    /// returns the STANDARD offset for an ambiguous time — so local midnight maps to 05:00Z, not 04:00Z.
    /// </summary>
    [Fact]
    public void StartUtc_OnTheDstEndDay_ResolvesTheAmbiguousMidnightWithTheStandardOffset()
    {
        DateTime start = LocalDayBoundary.StartUtc(new DateOnly(2026, 11, 1), AmbiguousMidnightZone());

        start.Should().Be(new DateTime(2026, 11, 1, 5, 0, 0, DateTimeKind.Utc),
            "00:00 local is ambiguous that day and the standard offset (UTC-05:00) wins, not the daylight one");
        start.Kind.Should().Be(DateTimeKind.Utc);
    }

    /// <summary>
    /// The zone the handler falls back to, without an exception path in between: UTC midnight is
    /// UTC midnight, which is the previous behavior of the inlined math.
    /// </summary>
    [Fact]
    public void StartUtc_WithUtc_UsesTheDayItself()
    {
        DateTime start = LocalDayBoundary.StartUtc(new DateOnly(2026, 3, 8), TimeZoneInfo.Utc);

        start.Should().Be(new DateTime(2026, 3, 8, 0, 0, 0, DateTimeKind.Utc));
    }
}
