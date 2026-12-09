namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Produces and reads the encoded per-candidate value carried in public form
    /// URLs. The payload contains ONLY opaque identifiers (campaign id, reference
    /// id, the delivery channel and whether this is the agent's copy) — never
    /// candidate PII — and is AES-256-GCM encrypted with a server-side key, so the
    /// URL is meaningless to anyone without this application's config.
    ///
    /// The encoded value is strictly alphanumeric (Base32, RFC 4648): some messaging and dialer systems
    /// substitute it into outbound messages and accept alphanumeric characters
    /// only there.
    /// </summary>
    public interface IFormLinkProtector
    {
        /// <summary>
        /// Encrypts (campaignId, referenceId, channel, isAgent) into an alphanumeric
        /// encoded value.
        ///
        /// The channel is the campaign's channel frozen at the moment the link was
        /// minted, so a later campaign edit cannot rewrite history for links already
        /// in candidates' hands. Pass null when the channel is unknown.
        ///
        /// <paramref name="isAgent"/> marks the agent's copy of the link. It is
        /// sealed INSIDE the encrypted payload rather than appended to the URL as a
        /// query string, for two reasons: a query string is not alphanumeric, and a
        /// flag the client can type is a flag the client can forge — a candidate
        /// could otherwise mark their own submission as agent-assisted. A candidate
        /// and an agent therefore receive two different codes for the same campaign
        /// and reference.
        /// </summary>
        string Protect(int campaignId, string referenceId, string? channel = null, bool isAgent = false);

        /// <summary>
        /// Attempts to decode an encoded value. Returns false for anything that is
        /// not a valid, untampered payload from this application (e.g. a classic
        /// recipient token, which callers should then try as a fallback).
        ///
        /// Accepts links minted before the alphanumeric format existed: those decode
        /// through the previous Base64Url/JSON path. <paramref name="channel"/> is
        /// null for links minted before the channel was carried, and
        /// <paramref name="isAgent"/> is false for links minted before the flag was
        /// sealed — callers fall back to the campaign's current channel and to the
        /// request's own source marker respectively.
        /// </summary>
        bool TryUnprotect(
            string encoded,
            out int campaignId,
            out string referenceId,
            out string? channel,
            out bool isAgent);
    }
}
