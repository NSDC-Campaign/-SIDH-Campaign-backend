using Microsoft.EntityFrameworkCore;
using SIDH_Api.Entities;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// One-off: encrypts every provider credential that is still stored in clear. Run it with
    /// <c>dotnet SIDH_Api.dll --encrypt-provider-secrets</c> (in Kudu on Azure, from
    /// <c>site/wwwroot</c>; locally <c>dotnet run -- --encrypt-provider-secrets</c>).
    ///
    /// Safe to repeat: values already encrypted are skipped, so running it again after adding a new
    /// provider row (entered in clear through SQL) encrypts just that one. It reports counts only,
    /// never a credential.
    /// </summary>
    public static class ProviderSecretMigration
    {
        public sealed record Result(int RowsExamined, int RowsChanged, int ValuesEncrypted, int AlreadyEncrypted);

        public static async Task<Result> EncryptAllAsync(
            SidhContext db, IProviderSecretProtector protector, CancellationToken cancellationToken = default)
        {
            if (!protector.IsConfigured)
            {
                throw new InvalidOperationException(
                    "Providers:EncryptionKey is not configured, so nothing can be encrypted. "
                    + "Set the App Service setting Providers__EncryptionKey (Base64 of 32 random bytes) first.");
            }

            List<CommunicationProvider> rows = await db.CommunicationProviders.ToListAsync(cancellationToken);
            int changed = 0, encrypted = 0, already = 0;

            foreach (CommunicationProvider row in rows)
            {
                bool rowChanged = false;
                foreach (var (get, set) in new (Func<string?>, Action<string>)[]
                {
                    (() => row.ApiKey, v => row.ApiKey = v),
                    (() => row.ApiSecret, v => row.ApiSecret = v),
                })
                {
                    string? value = get();
                    if (string.IsNullOrEmpty(value))
                    {
                        continue;
                    }

                    if (protector.IsProtected(value))
                    {
                        already++;
                        continue;
                    }

                    set(protector.Protect(value));
                    encrypted++;
                    rowChanged = true;
                }

                if (rowChanged) changed++;
            }

            if (changed > 0)
            {
                await db.SaveChangesAsync(cancellationToken);
            }

            return new Result(rows.Count, changed, encrypted, already);
        }
    }
}
