using System.Net;
using System.Net.Sockets;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Reduces what is stored about a candidate's device to what is actually useful.
    ///
    /// A full IP address and a raw User-Agent string are personal data (together they can single a
    /// device out), and the only reasons to keep anything are spotting abuse and diagnosing "the
    /// form does not work on my phone". Neither needs the exact address or the exact version
    /// string. So:
    ///  - the address is cut to its network: the last byte of an IPv4 address and the last 80 bits
    ///    of an IPv6 address are zeroed (the same reduction analytics tools call "anonymise IP"),
    ///    which still shows "the same network, many submissions";
    ///  - the User-Agent is reduced to browser, operating system and device class, e.g.
    ///    "Chrome/Android/mobile".
    /// </summary>
    public static class ClientPrivacy
    {
        /// <summary>Returns the network part of an address ("203.0.113.0", "2001:db8:abcd::"), or null if it is not an address.</summary>
        public static string? TruncateIp(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out IPAddress? address))
            {
                return null;
            }

            if (address.IsIPv4MappedToIPv6)
            {
                address = address.MapToIPv4();
            }

            byte[] bytes = address.GetAddressBytes();
            if (address.AddressFamily == AddressFamily.InterNetwork)
            {
                bytes[3] = 0;
            }
            else
            {
                // Keep the first 48 bits (the site prefix); zero the rest.
                for (int i = 6; i < bytes.Length; i++)
                {
                    bytes[i] = 0;
                }
            }

            return new IPAddress(bytes).ToString();
        }

        /// <summary>The address in a canonical form (an IPv4-mapped IPv6 address becomes plain IPv4), or null if it is not an address.</summary>
        public static string? NormaliseIp(string? ip)
        {
            if (string.IsNullOrWhiteSpace(ip) || !IPAddress.TryParse(ip.Trim(), out IPAddress? address))
            {
                return null;
            }

            return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
        }

        /// <summary>"Browser/OS/device", e.g. "Chrome/Android/mobile". Never the raw string or a version number.</summary>
        public static string? SummariseUserAgent(string? userAgent)
        {
            if (string.IsNullOrWhiteSpace(userAgent))
            {
                return null;
            }

            string ua = userAgent;
            bool Has(string token) => ua.Contains(token, StringComparison.OrdinalIgnoreCase);

            if (Has("bot") || Has("spider") || Has("crawler"))
            {
                return "Bot";
            }

            // Keypad (feature) phones. Checked first: a JioPhone's KaiOS browser also says "Android", and Opera Mini on a
            // keypad phone says "J2ME/MIDP". Device "keypad" is what DeviceGroup counts as a keypad phone.
            bool keypad = Has("KAIOS") || Has("Series30") || Has("Series40") || Has("S40OviBrowser")
                          || Has("J2ME") || Has("MIDP") || Has("MAUI");

            string os =
                Has("KAIOS") ? "KaiOS" :
                keypad ? "Feature" :
                Has("Android") ? "Android" :
                Has("iPhone") || Has("iPad") || Has("iPod") ? "iOS" :
                Has("Windows") ? "Windows" :
                Has("CrOS") ? "ChromeOS" :
                Has("Macintosh") || Has("Mac OS X") ? "macOS" :
                Has("Linux") ? "Linux" :
                "Other";

            // Order matters: most browsers also say "Chrome" and "Safari".
            string browser =
                Has("Edg/") || Has("EdgA/") || Has("EdgiOS/") ? "Edge" :
                Has("OPR/") || Has("Opera") ? "Opera" :
                Has("SamsungBrowser") ? "Samsung" :
                Has("Firefox/") || Has("FxiOS") ? "Firefox" :
                Has("; wv)") ? "WebView" :
                Has("CriOS") || Has("Chrome/") ? "Chrome" :
                Has("Safari/") ? "Safari" :
                "Other";

            string device =
                keypad ? "keypad" :
                Has("iPad") || Has("Tablet") ? "tablet" :
                Has("Mobile") || Has("Android") || Has("iPhone") ? "mobile" :
                "desktop";

            return $"{browser}/{os}/{device}";
        }
    }
}
