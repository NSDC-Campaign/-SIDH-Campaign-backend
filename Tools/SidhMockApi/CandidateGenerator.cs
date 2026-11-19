using System.Globalization;
using System.Text.Json.Serialization;

namespace SidhMockApi
{
    /// <summary>One candidate, in the same shape and field order as the SIDH mock that was in Azure API Management.</summary>
    public sealed class MockCandidate
    {
        [JsonPropertyName("referenceId")] public string ReferenceId { get; init; } = "";
        [JsonPropertyName("name")] public string? Name { get; init; }
        [JsonPropertyName("phone")] public string? Phone { get; init; }
        [JsonPropertyName("gender")] public string? Gender { get; init; }
        [JsonPropertyName("state")] public string? State { get; init; }
        [JsonPropertyName("stateId")] public int? StateId { get; init; }
        [JsonPropertyName("district")] public string? District { get; init; }
        [JsonPropertyName("districtId")] public int? DistrictId { get; init; }
        [JsonPropertyName("course")] public string? Course { get; init; }
        [JsonPropertyName("courseId")] public int? CourseId { get; init; }
        [JsonPropertyName("certificationDate")] public string? CertificationDate { get; init; }
        [JsonPropertyName("trainingPartner")] public string? TrainingPartner { get; init; }
        [JsonPropertyName("trainingPartnerId")] public int? TrainingPartnerId { get; init; }
        [JsonPropertyName("trainingCentre")] public string? TrainingCentre { get; init; }
        [JsonPropertyName("trainingCentreId")] public int? TrainingCentreId { get; init; }
        [JsonPropertyName("languagePreference")] public string? LanguagePreference { get; init; }
        [JsonPropertyName("registrationNumber")] public string? RegistrationNumber { get; init; }
        [JsonPropertyName("status")] public string? Status { get; init; }
    }

    /// <summary>
    /// Makes synthetic candidates on demand. Candidate number i is always the same for the same seed, whatever page it
    /// is asked for in, so paging is stable and test runs can be compared. Nothing is stored and nothing is real:
    ///
    /// - Names are random combinations of common first names and surnames.
    /// - Phone numbers are 10 digits starting with 5. Indian mobile numbers start with 6 to 9, so these are not anyone's
    ///   number and cannot be dialled. Even so, never point a real dialer, SMS or WhatsApp gateway at this data.
    /// - State IDs, names and language codes match the platform's States table, so campaigns that target a state find
    ///   candidates in it.
    /// - About 3% of records have the optional fields empty (null), like record SIDH009 in the original mock.
    /// </summary>
    public static class CandidateGenerator
    {
        private sealed record StateInfo(int Id, string Name, string Code, string Language, int Weight, string[] Districts);

        // StateID, StateName, StateCode and LanguageCode as in the platform's States table. The weight spreads
        // candidates roughly by population; the district names are real, their IDs are made up (state * 100 + n).
        private static readonly StateInfo[] States =
        {
            new(1, "Andhra Pradesh", "AP", "en", 5, new[] { "Visakhapatnam", "Vijayawada", "Guntur", "Nellore", "Kurnool" }),
            new(2, "Arunachal Pradesh", "AR", "en", 1, new[] { "Itanagar", "Tawang" }),
            new(3, "Assam", "AS", "en", 3, new[] { "Kamrup", "Dibrugarh", "Jorhat", "Silchar" }),
            new(4, "Bihar", "BR", "en", 7, new[] { "Patna", "Gaya", "Muzaffarpur", "Bhagalpur", "Darbhanga" }),
            new(5, "Chhattisgarh", "CG", "en", 3, new[] { "Raipur", "Bilaspur", "Durg" }),
            new(6, "Goa", "GA", "en", 1, new[] { "North Goa", "South Goa" }),
            new(7, "Gujarat", "GJ", "en", 6, new[] { "Ahmedabad", "Surat", "Vadodara", "Rajkot", "Bhavnagar" }),
            new(8, "Haryana", "HR", "hi", 6, new[] { "Gurugram", "Faridabad", "Hisar", "Karnal", "Rohtak", "Panipat", "Ambala" }),
            new(9, "Himachal Pradesh", "HP", "en", 1, new[] { "Shimla", "Kangra", "Mandi" }),
            new(10, "Jharkhand", "JH", "en", 3, new[] { "Ranchi", "Jamshedpur", "Dhanbad" }),
            new(11, "Karnataka", "KA", "en", 5, new[] { "Bengaluru Urban", "Mysuru", "Hubballi", "Mangaluru", "Belagavi" }),
            new(12, "Kerala", "KL", "en", 3, new[] { "Thiruvananthapuram", "Kochi", "Kozhikode", "Thrissur" }),
            new(13, "Madhya Pradesh", "MP", "en", 6, new[] { "Bhopal", "Indore", "Jabalpur", "Gwalior", "Ujjain" }),
            new(14, "Maharashtra", "MH", "mr", 9, new[] { "Pune", "Mumbai Suburban", "Nagpur", "Nashik", "Aurangabad", "Thane" }),
            new(15, "Manipur", "MN", "en", 1, new[] { "Imphal West", "Imphal East" }),
            new(16, "Meghalaya", "ML", "en", 1, new[] { "East Khasi Hills", "West Garo Hills" }),
            new(17, "Mizoram", "MZ", "en", 1, new[] { "Aizawl", "Lunglei" }),
            new(18, "Nagaland", "NL", "en", 1, new[] { "Kohima", "Dimapur" }),
            new(19, "Odisha", "OD", "en", 4, new[] { "Khordha", "Cuttack", "Ganjam", "Sambalpur" }),
            new(20, "Punjab", "PB", "pa", 5, new[] { "Amritsar", "Ludhiana", "Jalandhar", "Patiala", "Bathinda" }),
            new(21, "Rajasthan", "RJ", "en", 6, new[] { "Jaipur", "Jodhpur", "Udaipur", "Kota", "Ajmer", "Bikaner" }),
            new(22, "Sikkim", "SK", "en", 1, new[] { "Gangtok", "Namchi" }),
            new(23, "Tamil Nadu", "TN", "en", 6, new[] { "Chennai", "Coimbatore", "Madurai", "Tiruchirappalli", "Salem" }),
            new(24, "Telangana", "TS", "en", 4, new[] { "Hyderabad", "Warangal", "Karimnagar", "Nizamabad" }),
            new(25, "Tripura", "TR", "en", 1, new[] { "West Tripura", "Gomati" }),
            new(26, "Uttar Pradesh", "UP", "hi", 12, new[] { "Lucknow", "Kanpur Nagar", "Agra", "Varanasi", "Prayagraj", "Meerut", "Gorakhpur" }),
            new(27, "Uttarakhand", "UK", "en", 2, new[] { "Dehradun", "Haridwar", "Nainital" }),
            new(28, "West Bengal", "WB", "en", 6, new[] { "Kolkata", "Howrah", "North 24 Parganas", "Darjeeling" }),
            new(29, "Andaman and Nicobar Islands", "AN", "en", 1, new[] { "South Andaman" }),
            new(30, "Chandigarh", "CH", "en", 1, new[] { "Chandigarh" }),
            new(31, "Dadra and Nagar Haveli and Daman and Diu", "DN", "en", 1, new[] { "Dadra and Nagar Haveli", "Daman" }),
            new(32, "Delhi", "DL", "hi", 4, new[] { "New Delhi", "South Delhi", "North West Delhi", "East Delhi" }),
            new(33, "Jammu and Kashmir", "JK", "en", 2, new[] { "Jammu", "Srinagar", "Anantnag" }),
            new(34, "Ladakh", "LA", "en", 1, new[] { "Leh", "Kargil" }),
            new(35, "Lakshadweep", "LD", "en", 1, new[] { "Lakshadweep" }),
            new(36, "Puducherry", "PY", "en", 1, new[] { "Puducherry", "Karaikal" }),
        };

        private static readonly (int Id, string Name)[] Courses =
        {
            (12, "Data Entry Operator"), (19, "Retail Sales Associate"), (28, "Sewing Machine Operator"), (41, "Mason General"),
            (47, "Electrician"), (51, "Plumber"), (56, "Field Technician - AC"), (63, "Welder"),
            (74, "Automotive Service Technician"), (88, "Solar Panel Installation Technician"), (92, "General Duty Assistant"),
            (95, "Beauty Therapist"), (101, "Customer Care Executive"), (107, "Warehouse Packer"), (113, "CCTV Installation Technician"),
            (118, "Food and Beverage Service Steward"), (124, "Two-Wheeler Service Technician"), (131, "Assistant Electrician"),
        };

        private static readonly (int Id, string Name)[] Partners =
        {
            (1204, "Skill India Partner Pvt Ltd"), (1318, "Aarohan Skills Foundation"), (1451, "Northern Skills Academy Pvt Ltd"),
            (1602, "Deccan Vocational Trust"), (1677, "Eastern Livelihoods Society"), (1715, "Bharat Kaushal Kendra Pvt Ltd"),
            (1789, "Southern Skills Mission Trust"), (1843, "Pragati Training Services LLP"),
        };

        private static readonly string[] MaleNames =
        {
            "Aarav", "Aditya", "Akash", "Amit", "Anil", "Arjun", "Deepak", "Dinesh", "Gaurav", "Harish", "Imran", "Karan",
            "Kunal", "Mahesh", "Manoj", "Mohit", "Nikhil", "Pankaj", "Prakash", "Rahul", "Rajesh", "Ravi", "Rohit", "Sachin",
            "Sandeep", "Sanjay", "Suresh", "Tarun", "Varun", "Vikas", "Vinod", "Yash", "Zaid", "Abdul", "Gurpreet", "Harpreet",
        };

        private static readonly string[] FemaleNames =
        {
            "Aarti", "Ananya", "Anjali", "Divya", "Fatima", "Geeta", "Jyoti", "Kavita", "Komal", "Lakshmi", "Meena", "Neha",
            "Nisha", "Pooja", "Priya", "Rekha", "Ritu", "Sakshi", "Sana", "Seema", "Shalini", "Simran", "Sneha", "Sunita",
            "Swati", "Tanvi", "Usha", "Vandana", "Yasmin", "Rupinder",
        };

        private static readonly string[] Surnames =
        {
            "Sharma", "Verma", "Gupta", "Kumar", "Singh", "Yadav", "Jain", "Patel", "Shah", "Reddy", "Nair", "Iyer", "Das",
            "Ghosh", "Bose", "Khan", "Ahmed", "Ansari", "Mishra", "Pandey", "Tiwari", "Chauhan", "Rathore", "Joshi", "Kulkarni",
            "Patil", "Deshmukh", "Naidu", "Rao", "Menon", "Pillai", "Gill", "Sandhu", "Saxena", "Agarwal", "Mehta", "Sinha",
        };

        private static readonly string?[] Statuses = { "Certified", "Certified", "Certified", "Placed", "Placed", "Assessment Pending", "Dropped Out" };

        private static readonly int TotalWeight = States.Sum(s => s.Weight);

        /// <summary>True when the platform's States table has this state ID.</summary>
        public static bool IsKnownState(int stateId) => States.Any(s => s.Id == stateId);

        /// <param name="stateId">
        /// The state to put the candidate in (MockSidh:States). Null = spread over all states by population. Either way
        /// the same random picks are made, so the rest of the record does not depend on it.
        /// </param>
        public static MockCandidate Create(int index, int seed, int? stateId = null)
        {
            var r = new SplitMix(seed, index);
            StateInfo picked = PickState(r.Next(TotalWeight));
            StateInfo state = stateId is int id ? States.FirstOrDefault(s => s.Id == id) ?? picked : picked;
            int districtNo = r.Next(state.Districts.Length);
            string district = state.Districts[districtNo];
            var course = Courses[r.Next(Courses.Length)];
            var partner = Partners[r.Next(Partners.Length)];
            bool female = r.Next(100) < 42;
            string first = female ? FemaleNames[r.Next(FemaleNames.Length)] : MaleNames[r.Next(MaleNames.Length)];
            string last = Surnames[r.Next(Surnames.Length)];
            int centreNo = 1 + r.Next(4);
            DateOnly certified = new DateOnly(2024, 11, 1).AddDays(r.Next(740));
            bool sparse = r.Next(100) < 3;   // like SIDH009: optional fields empty
            string? status = Statuses[r.Next(Statuses.Length)];
            string? language = r.Next(100) < 85 ? state.Language : "en";

            return new MockCandidate
            {
                ReferenceId = "SIDHM" + (index + 1).ToString("D7", CultureInfo.InvariantCulture),
                Name = first + " " + last,
                // 10 digits starting with 5: not a valid Indian mobile number (those start with 6-9), so nobody's.
                Phone = "5" + r.Next(100_000_000, 1_000_000_000).ToString(CultureInfo.InvariantCulture),
                Gender = r.Next(1000) < 3 ? "Other" : female ? "Female" : "Male",
                State = state.Name,
                StateId = state.Id,
                District = district,
                DistrictId = state.Id * 100 + districtNo + 1,
                Course = course.Name,
                CourseId = course.Id,
                CertificationDate = sparse ? null : certified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                TrainingPartner = partner.Name,
                TrainingPartnerId = partner.Id,
                TrainingCentre = district + " Centre " + centreNo,
                TrainingCentreId = 50000 + state.Id * 100 + (districtNo + 1) * 10 + centreNo,
                LanguagePreference = sparse ? null : language,
                RegistrationNumber = "REG/" + state.Code + "/" + certified.Year + "/" + r.Next(10_000_000).ToString("D7", CultureInfo.InvariantCulture),
                Status = sparse ? null : status,
            };
        }

        /// <summary>
        /// The state candidate <paramref name="index"/> is in, without building the whole record: the state is the
        /// first random pick in <see cref="Create"/>, so this matches it exactly. Used to index candidates by state.
        /// </summary>
        public static int StateIdOf(int index, int seed)
        {
            var r = new SplitMix(seed, index);
            return PickState(r.Next(TotalWeight)).Id;
        }

        private static StateInfo PickState(int roll)
        {
            foreach (StateInfo s in States)
            {
                if (roll < s.Weight)
                {
                    return s;
                }

                roll -= s.Weight;
            }

            return States[^1];
        }

        /// <summary>
        /// A small deterministic random source (SplitMix64) seeded by the seed and the candidate's number, so candidate i
        /// is the same on every run and every machine, independent of .NET's own Random.
        /// </summary>
        private struct SplitMix
        {
            private ulong _state;

            public SplitMix(int seed, int index) => _state = ((ulong)(uint)seed << 32) ^ (ulong)(uint)index ^ 0x9E3779B97F4A7C15UL;

            private ulong NextULong()
            {
                ulong z = _state += 0x9E3779B97F4A7C15UL;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }

            public int Next(int max) => max <= 0 ? 0 : (int)(NextULong() % (ulong)max);

            public int Next(int min, int max) => min + Next(max - min);
        }
    }
}
