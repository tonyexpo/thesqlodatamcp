using TheSqlODataMcp.Web.Hosting;
using TheSqlODataMcp.Web.Hosting.Admin;
using TheSqlODataMcp.Web.Hosting.OAuth;

var builder = WebApplication.CreateBuilder(args);

// SQL-15 log floor (handoff section 20): these categories write request targets (OData $filter literals), tokens,
// message payloads or SQL command text. The floor is applied in code, after configuration, so an operator who raises
// the default level for diagnosis cannot start logging literals, tokens or returned data by accident.
GatewayLogFloor.Apply(builder.Logging);

builder.Services.AddGatewayHosting(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

app.UseGatewayExceptionHandling();
app.UseForwardedHeaders();
app.UseRateLimiter();
app.UseGatewayAuthentication();
app.UseAuthorization();
app.MapGatewayHealthEndpoints();
app.MapGatewayOAuth();
app.MapGatewayAdmin();
app.MapGatewayApis();

app.Run();

public partial class Program;
