using TheSqlODataMcp.Web.Hosting;
using TheSqlODataMcp.Web.Hosting.Admin;
using TheSqlODataMcp.Web.Hosting.OAuth;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGatewayHosting(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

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
