using Microsoft.AspNetCore.Server.Kestrel.Core;
using TicketCapacityService.Configuration;
using TicketCapacityService.Services;

var builder = WebApplication.CreateBuilder(args);

var port = builder.Configuration.GetValue<int?>("GrpcPort") ?? 5002;
builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(port, listenOptions =>
    {
        listenOptions.Protocols = HttpProtocols.Http2;
    });
});

var assignmentConfig = AssignmentConfig.Load();
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton<TicketCapacityStore>();
builder.Services.AddGrpc();

var app = builder.Build();

app.MapGrpcService<TicketCapacityGrpcService>();
app.MapGet("/", () => $"TicketCapacityService (Assignment {assignmentConfig.AssignmentNumber}, Project {assignmentConfig.Project}) exposes gRPC on HTTP/2.");

app.Run();

public partial class Program;
