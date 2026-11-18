using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.SmsTemplates;
using SIDH_Api.Entities;

using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class StateService : IStateService
    {
        private readonly SidhContext _db;

        public StateService(SidhContext db)
        {
            _db = db;
        }

        public async Task<ServiceResult<IReadOnlyList<StateDto>>> GetStatesAsync(CancellationToken cancellationToken = default)
        {
            List<StateDto> states = await _db.States.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.StateName)
                .Select(s => new StateDto
                {
                    StateId = s.StateId,
                    StateName = s.StateName,
                    LanguageCode = s.LanguageCode,
                    IsActive = s.IsActive,
                })
                .ToListAsync(cancellationToken);

            return ServiceResult<IReadOnlyList<StateDto>>.Ok(states);
        }

        public async Task<IReadOnlyDictionary<string, int>> GetStateIdMapAsync(CancellationToken cancellationToken = default)
        {
            List<State> rows = await _db.States.AsNoTracking()
                .Where(s => s.IsActive)
                .ToListAsync(cancellationToken);

            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (State row in rows)
            {
                map[row.StateName] = row.StateId;
            }

            return map;
        }

        public async Task<IReadOnlyDictionary<string, string?>> GetStateLanguageMapAsync(CancellationToken cancellationToken = default)
        {
            List<State> rows = await _db.States.AsNoTracking()
                .Where(s => s.IsActive)
                .ToListAsync(cancellationToken);

            var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (State row in rows)
            {
                map[row.StateName] = row.LanguageCode;
            }

            return map;
        }
    }
}
