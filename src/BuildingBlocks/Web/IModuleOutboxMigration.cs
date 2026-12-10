using Microsoft.AspNetCore.Builder;

namespace BuildingBlocks.Web;

public interface IModuleOutboxMigration<TModule>
{
    void Apply(IApplicationBuilder app, bool ensureDatabaseCreated = false);
}
