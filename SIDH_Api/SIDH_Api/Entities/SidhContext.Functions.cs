using Microsoft.EntityFrameworkCore;
using SIDH_Api.Helpers;

namespace SIDH_Api.Entities;

public partial class SidhContext
{
    // Query functions only: nothing here changes the database.
    partial void OnModelCreatingPartial(ModelBuilder modelBuilder) => AnswerGrouping.Register(modelBuilder);
}
