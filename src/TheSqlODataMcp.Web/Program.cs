using TheSqlODataMcp.Web.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGatewayHosting(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

app.UseForwardedHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.MapGatewayHealthEndpoints();
app.MapGatewayApis();

app.Run();

public partial class Program;
