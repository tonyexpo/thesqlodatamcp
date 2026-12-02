using TheSqlODataMcp.Web.Hosting;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddGatewayHosting(builder.Configuration, builder.Environment.ContentRootPath);

var app = builder.Build();

app.UseForwardedHeaders();
app.MapGatewayHealthEndpoints();

app.Run();

public partial class Program;
