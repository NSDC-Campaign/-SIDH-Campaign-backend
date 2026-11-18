using System.Collections;
using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Bounds a submitted dictionary: how many entries it may carry, and how long
    /// any single value may be.
    ///
    /// DataAnnotations covers strings and collections but has nothing for a
    /// dictionary, which is how the form-submission endpoint receives its answers.
    /// That endpoint is anonymous — a candidate reaches it with a link, not a login
    /// — and every entry becomes a FormResponseDetail row, so an unbounded payload
    /// is write amplification: one request, arbitrarily many inserts.
    ///
    /// Rejecting at the model-binding edge rather than trimming later means the
    /// oversized request never reaches the database at all.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false)]
    public sealed class BoundedDictionaryAttribute : ValidationAttribute
    {
        public BoundedDictionaryAttribute(int maxEntries, int maxValueLength)
        {
            MaxEntries = maxEntries;
            MaxValueLength = maxValueLength;
        }

        public int MaxEntries { get; }

        public int MaxValueLength { get; }

        protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
        {
            if (value is null)
            {
                return ValidationResult.Success;
            }

            if (value is not IDictionary dictionary)
            {
                return ValidationResult.Success;
            }

            if (dictionary.Count > MaxEntries)
            {
                // Deliberately does not report the submitted count — the message is
                // the limit, not a measurement of the attacker's payload.
                return new ValidationResult($"A submission may contain at most {MaxEntries} fields.");
            }

            foreach (DictionaryEntry entry in dictionary)
            {
                if (entry.Value is string s && s.Length > MaxValueLength)
                {
                    return new ValidationResult($"A submitted value may be at most {MaxValueLength} characters.");
                }
            }

            return ValidationResult.Success;
        }
    }
}
