using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// AES-256-GCM implementation of <see cref="IFormLinkProtector"/>. Envelope
    /// layout is nonce(12) || tag(16) || ciphertext, Base32-encoded (RFC 4648, no
    /// padding) so the value is strictly alphanumeric — some messaging and dialer systems substitute it
    /// into outbound messages and accept nothing else there.
    ///
    /// The key comes from App:LinkEncryptionKey — a fixed, config-supplied key
    /// (rather than ASP.NET Data Protection's machine store) so previously issued
    /// links survive app restarts and horizontal scale-out.
    ///
    /// ------------------------------------------------------------------
    /// PAYLOAD FORMAT (version 1, binary)
    ///
    ///   [0]      version, currently 1
    ///   [1]      flags: bits 1-7 channel ordinal, bit 0 the agent marker
    ///   [2..5]   campaign id, 32-bit big-endian
    ///   [6]      reference id length in bytes (1-255)
    ///   [7..]    reference id, UTF-8
    ///
    /// Binary rather than JSON because the encoding change would otherwise make
    /// links LONGER: the same facts as JSON cost 38 bytes and encode to 106
    /// characters, where this costs 14 and encodes to 68 — shorter than the 88 the
    /// previous Base64Url format produced. The version byte is what lets this
    /// layout change again later without stranding links already in circulation.
    ///
    /// ------------------------------------------------------------------
    /// READING OLDER LINKS
    ///
    /// Links minted before this format are Base64Url over a JSON payload and are
    /// still in candidates' hands and in CampaignRecipients.FormLinkCode, so
    /// decoding tries the current format first and falls back.
    ///
    /// Trying two formats is safe rather than merely convenient: GCM authenticates
    /// the ciphertext, so a value decoded under the wrong format fails the tag
    /// check and is rejected. It cannot silently produce a wrong-but-plausible
    /// campaign or reference.
    /// </summary>
    public class FormLinkProtector : IFormLinkProtector
    {
        private const int NonceSize = 12;
        private const int TagSize = 16;

        /// <summary>Current payload version. Bump when the byte layout changes.</summary>
        private const byte PayloadVersion = 1;

        /// <summary>Reference ids are length-prefixed with a single byte.</summary>
        private const int MaxReferenceBytes = 255;

        /// <summary>
        /// Channel ordinals. These are written into links that outlive any given
        /// deployment, so the numbers are FIXED — append new channels, never
        /// renumber existing ones, or old links start reporting the wrong channel.
        /// </summary>
        private static readonly string[] ChannelOrdinals =
        {
            "",                       // 0 — unknown / not carried
            CampaignChannel.Sms,      // 1
            CampaignChannel.WhatsApp, // 2
            CampaignChannel.Ivrs,     // 3
            CampaignChannel.Form,     // 4
        };

        private readonly byte[] _key;

        public FormLinkProtector(IOptions<AppSettings> settings)
        {
            string? configured = settings.Value.LinkEncryptionKey;
            if (string.IsNullOrWhiteSpace(configured))
            {
                throw new InvalidOperationException(
                    "App:LinkEncryptionKey is not configured. Set it to a Base64-encoded 32-byte key.");
            }

            _key = Convert.FromBase64String(configured);
            if (_key.Length != 32)
            {
                throw new InvalidOperationException("App:LinkEncryptionKey must decode to exactly 32 bytes.");
            }
        }

        public string Protect(int campaignId, string referenceId, string? channel = null, bool isAgent = false)
        {
            byte[] plaintext = PackPayload(campaignId, referenceId, channel, isAgent);

            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] ciphertext = new byte[plaintext.Length];

            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, plaintext, ciphertext, tag);

            byte[] output = new byte[NonceSize + TagSize + ciphertext.Length];
            nonce.CopyTo(output, 0);
            tag.CopyTo(output, NonceSize);
            ciphertext.CopyTo(output, NonceSize + TagSize);

            return Base32Url.Encode(output);
        }

        public bool TryUnprotect(
            string encoded,
            out int campaignId,
            out string referenceId,
            out string? channel,
            out bool isAgent)
        {
            campaignId = 0;
            referenceId = string.Empty;
            channel = null;
            isAgent = false;

            if (string.IsNullOrWhiteSpace(encoded))
            {
                return false;
            }

            // Current format: Base32 envelope over a binary payload.
            if (Base32Url.TryDecode(encoded, out byte[] data)
                && TryOpen(data, out byte[] payload)
                && TryUnpackPayload(payload, out campaignId, out referenceId, out channel, out isAgent))
            {
                return true;
            }

            // Links issued before the alphanumeric format: Base64Url over JSON.
            return TryUnprotectLegacy(encoded, out campaignId, out referenceId, out channel);
        }

        // ------------------------------------------------------------- payload

        private static byte[] PackPayload(int campaignId, string referenceId, string? channel, bool isAgent)
        {
            byte[] reference = Encoding.UTF8.GetBytes(referenceId ?? string.Empty);
            if (reference.Length > MaxReferenceBytes)
            {
                throw new ArgumentException(
                    $"Reference id is longer than {MaxReferenceBytes} bytes and cannot be sealed into a form link.",
                    nameof(referenceId));
            }

            byte[] payload = new byte[7 + reference.Length];
            payload[0] = PayloadVersion;
            payload[1] = (byte)((ChannelOrdinal(channel) << 1) | (isAgent ? 1 : 0));
            BinaryPrimitives.WriteInt32BigEndian(payload.AsSpan(2, 4), campaignId);
            payload[6] = (byte)reference.Length;
            reference.CopyTo(payload, 7);

            return payload;
        }

        private static bool TryUnpackPayload(
            byte[] payload, out int campaignId, out string referenceId, out string? channel, out bool isAgent)
        {
            campaignId = 0;
            referenceId = string.Empty;
            channel = null;
            isAgent = false;

            if (payload.Length < 7 || payload[0] != PayloadVersion)
            {
                return false;
            }

            int referenceLength = payload[6];
            if (payload.Length != 7 + referenceLength || referenceLength == 0)
            {
                return false;
            }

            isAgent = (payload[1] & 0x01) != 0;
            channel = ChannelFromOrdinal(payload[1] >> 1);
            campaignId = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(2, 4));
            referenceId = Encoding.UTF8.GetString(payload, 7, referenceLength);

            return campaignId > 0 && referenceId.Length > 0;
        }

        private static int ChannelOrdinal(string? channel)
        {
            if (string.IsNullOrWhiteSpace(channel))
            {
                return 0;
            }

            for (int i = 1; i < ChannelOrdinals.Length; i++)
            {
                if (string.Equals(ChannelOrdinals[i], channel, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }

            // An unrecognised channel is recorded as "not carried" rather than
            // guessed at, so the submission falls back to the campaign's own value.
            return 0;
        }

        private static string? ChannelFromOrdinal(int ordinal) =>
            ordinal > 0 && ordinal < ChannelOrdinals.Length ? ChannelOrdinals[ordinal] : null;

        // ------------------------------------------------------------- envelope

        /// <summary>Splits and authenticates an envelope. False when the tag does not verify.</summary>
        private bool TryOpen(byte[] data, out byte[] payload)
        {
            payload = Array.Empty<byte>();

            if (data.Length <= NonceSize + TagSize)
            {
                return false;
            }

            byte[] nonce = data[..NonceSize];
            byte[] tag = data[NonceSize..(NonceSize + TagSize)];
            byte[] ciphertext = data[(NonceSize + TagSize)..];
            byte[] plaintext = new byte[ciphertext.Length];

            try
            {
                using var aes = new AesGcm(_key, TagSize);
                aes.Decrypt(nonce, ciphertext, tag, plaintext);
            }
            catch (CryptographicException)
            {
                // Tampered, foreign, or simply not one of ours.
                return false;
            }

            payload = plaintext;
            return true;
        }

        // --------------------------------------------------------------- legacy

        /// <summary>
        /// Reads a link minted before the alphanumeric format: Base64Url envelope
        /// over a JSON payload. Kept so links already sent to candidates, and those
        /// recorded in CampaignRecipients.FormLinkCode, keep resolving. Removable
        /// once every such link has passed its campaign's useful life.
        /// </summary>
        private bool TryUnprotectLegacy(string encoded, out int campaignId, out string referenceId, out string? channel)
        {
            campaignId = 0;
            referenceId = string.Empty;
            channel = null;

            byte[] data;
            try
            {
                data = FromBase64Url(encoded);
            }
            catch (FormatException)
            {
                return false;
            }

            if (!TryOpen(data, out byte[] plaintext))
            {
                return false;
            }

            try
            {
                LegacyLinkPayload? payload = JsonSerializer.Deserialize<LegacyLinkPayload>(plaintext);
                if (payload is null || payload.C <= 0 || string.IsNullOrWhiteSpace(payload.R))
                {
                    return false;
                }

                campaignId = payload.C;
                referenceId = payload.R;
                channel = string.IsNullOrWhiteSpace(payload.Ch) ? null : payload.Ch;
                return true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static byte[] FromBase64Url(string encoded)
        {
            string s = encoded.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(s.PadRight(s.Length + (4 - s.Length % 4) % 4, '='));
        }

        private sealed class LegacyLinkPayload
        {
            public int C { get; set; }

            public string R { get; set; } = string.Empty;

            /// <summary>Delivery channel (SMS / WhatsApp) frozen when the link was minted.</summary>
            public string? Ch { get; set; }
        }
    }
}
