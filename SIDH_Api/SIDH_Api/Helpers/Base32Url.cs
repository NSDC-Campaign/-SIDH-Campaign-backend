namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Base32 (RFC 4648) without padding — alphabet A-Z and 2-7, so the output is
    /// strictly alphanumeric.
    ///
    /// Why not Base64Url, which the form links used before: its alphabet includes
    /// '-' and '_', and some messaging and dialer systems accept alphanumeric characters only in
    /// the dynamic value it substitutes into a message. Base32 is the standard
    /// encoding that satisfies that without inventing one.
    ///
    /// Why not Base62, which would be ~10 characters shorter: converting bytes to
    /// base 62 is arithmetic on a big integer, and a leading zero byte carries no
    /// numeric value — it is silently lost, so a payload beginning 0x00 decodes one
    /// byte short. Our envelope starts with a random nonce, so that would corrupt
    /// roughly one link in 256: rare enough to survive testing, frequent enough to
    /// matter in production. Base32 chunks bits and has no such case.
    ///
    /// Padding is omitted because the decoder derives the byte count from the input
    /// length, and '=' is not alphanumeric.
    /// </summary>
    public static class Base32Url
    {
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

        /// <summary>Reverse lookup for decoding; -1 marks a character outside the alphabet.</summary>
        private static readonly sbyte[] Lookup = BuildLookup();

        public static string Encode(ReadOnlySpan<byte> data)
        {
            if (data.Length == 0)
            {
                return string.Empty;
            }

            // 5 bits per character, rounded up.
            int length = (data.Length * 8 + 4) / 5;
            char[] output = new char[length];

            int buffer = 0;
            int bitsInBuffer = 0;
            int position = 0;

            foreach (byte b in data)
            {
                buffer = (buffer << 8) | b;
                bitsInBuffer += 8;

                while (bitsInBuffer >= 5)
                {
                    bitsInBuffer -= 5;
                    output[position++] = Alphabet[(buffer >> bitsInBuffer) & 0x1F];
                }
            }

            // Trailing bits form one more character, left-aligned per RFC 4648.
            if (bitsInBuffer > 0)
            {
                output[position++] = Alphabet[(buffer << (5 - bitsInBuffer)) & 0x1F];
            }

            return new string(output, 0, position);
        }

        /// <summary>
        /// Decodes Base32 text. Returns false for anything containing a character
        /// outside the alphabet, rather than skipping it — a link that is not
        /// exactly what we issued should be refused, not silently repaired.
        /// </summary>
        public static bool TryDecode(string? encoded, out byte[] data)
        {
            data = Array.Empty<byte>();

            if (string.IsNullOrEmpty(encoded))
            {
                return false;
            }

            byte[] output = new byte[encoded.Length * 5 / 8];
            int buffer = 0;
            int bitsInBuffer = 0;
            int position = 0;

            foreach (char c in encoded)
            {
                if (c >= Lookup.Length)
                {
                    return false;
                }

                sbyte value = Lookup[c];
                if (value < 0)
                {
                    return false;
                }

                // Cast away the sign: value is 0..31 here, but OR-ing an sbyte
                // sign-extends and the compiler rightly warns about it.
                buffer = (buffer << 5) | (byte)value;
                bitsInBuffer += 5;

                if (bitsInBuffer >= 8)
                {
                    bitsInBuffer -= 8;
                    if (position >= output.Length)
                    {
                        // More data than the length implied — malformed input.
                        return false;
                    }

                    output[position++] = (byte)((buffer >> bitsInBuffer) & 0xFF);
                }
            }

            if (position != output.Length)
            {
                return false;
            }

            // RFC 4648: bits left over that do not complete a byte MUST be zero.
            // Without this the encoding is non-canonical — the spare bits in the
            // final character are ignored on decode, so several different strings
            // decode to the same bytes and therefore resolve to the same link.
            // Measured: 1 of 68 single-character mutations of a real link survived
            // this way. Harmless in itself (identical payload, identical access),
            // but it means a link has no single canonical spelling, which breaks
            // any later attempt to compare or deduplicate codes as strings.
            if (bitsInBuffer > 0 && (buffer & ((1 << bitsInBuffer) - 1)) != 0)
            {
                return false;
            }

            data = output;
            return true;
        }

        private static sbyte[] BuildLookup()
        {
            var table = new sbyte[128];
            Array.Fill(table, (sbyte)-1);

            for (int i = 0; i < Alphabet.Length; i++)
            {
                table[Alphabet[i]] = (sbyte)i;

                // Accept lower case on the way in. Nothing in the pipeline should
                // change case, but tolerating it on decode costs nothing and turns
                // a would-be dead link into a working one.
                table[char.ToLowerInvariant(Alphabet[i])] = (sbyte)i;
            }

            return table;
        }
    }
}
