using System;

namespace SIDH_Api.Entities;

/// <summary>
/// A candidate opened their form link, on one kind of device. One row per campaign, candidate and device group; opening
/// again on the same kind of device adds to <see cref="OpenCount"/>. Recorded when the page starts loading (Scripts/
/// 2026-12-09_FormOpens.sql), so it also counts phones whose browser cannot run the form itself. Holds no name, number,
/// full browser text or screen size: only the reference ID and the device summary.
/// </summary>
public partial class FormOpen
{
    public long FormOpenId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    /// <summary>Android, iPhone / iPad, Keypad phone, Computer or Unknown (see Helpers/DeviceGroup).</summary>
    public string DeviceGroup { get; set; } = null!;

    /// <summary>"Browser/OS/device", e.g. "Firefox/KaiOS/keypad" — never the raw browser text.</summary>
    public string? UserAgent { get; set; }

    public int OpenCount { get; set; }

    public DateTime FirstOpenedDate { get; set; }

    public DateTime LastOpenedDate { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
