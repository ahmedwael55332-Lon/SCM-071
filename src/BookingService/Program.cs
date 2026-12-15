using System.Security.Claims;
using System.Text;
using BookingService.Configuration;
using BookingService.Services;
using BookingService.Soap;
using BookingService.Swagger;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;

AppContext.SetSwitch("System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

var builder = WebApplication.CreateBuilder(args);

var restPort = builder.Configuration.GetValue<int?>("RestPort") ?? 5001;
var soapPort = builder.Configuration.GetValue<int?>("SoapPort") ?? 5003;

builder.WebHost.ConfigureKestrel(options =>
{
    options.ListenAnyIP(restPort, listenOptions =>
    {
        listenOptions.Protocols = HttpProtocols.Http1;
    });
    if (soapPort > 0 && soapPort != restPort)
    {
        options.ListenAnyIP(soapPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1;
        });
    }
});

var signingKey = builder.Configuration["Jwt:SigningKey"]
                 ?? Environment.GetEnvironmentVariable("JWT_SIGNING_KEY");
if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException(
        "JWT signing key must be supplied at runtime via 'Jwt__SigningKey' or 'JWT_SIGNING_KEY' (at least 32 bytes). Secrets must not be committed to Git.");
}

var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "scm-4072-auth";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "scm-4072-api";

var assignmentConfig = AssignmentConfig.Load();
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton<BookingStore>();
builder.Services.AddSingleton<BookingNotificationHub>();
builder.Services.AddTransient<AvailabilitySoapService>();

var grpcAddress = builder.Configuration["TicketCapacityGrpcUrl"] ?? "http://localhost:5002";
builder.Services.AddGrpcClient<TicketCapacity.Grpc.TicketCapacityService.TicketCapacityServiceClient>(options =>
{
    options.Address = new Uri(grpcAddress);
});

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateIssuer = true,
            ValidIssuer = jwtIssuer,
            ValidateAudience = true,
            ValidAudience = jwtAudience,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero,
            NameClaimType = ClaimTypes.Name,
            RoleClaimType = ClaimTypes.Role
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (string.IsNullOrEmpty(context.Token) &&
                    context.Request.Path.StartsWithSegments("/ws") &&
                    context.Request.Query.TryGetValue("access_token", out var accessToken))
                {
                    context.Token = accessToken.ToString();
                }

                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = $"Events Booking API (Assignment {assignmentConfig.AssignmentNumber})",
        Version = "v1",
        Description = $"Service A (Booking) for Student ID {assignmentConfig.StudentId}. " +
                      $"Business Rule: {assignmentConfig.BusinessRule.Description}"
    });

    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter a signed JWT access token."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });

    var xmlFile = $"{typeof(Program).Assembly.GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }

    options.SchemaFilter<ExampleSchemaFilter>();
    options.OperationFilter<ExampleOperationFilter>();
});

var app = builder.Build();

// Enforce internal-only SOAP port boundary: SOAP is served only on SoapPort (5003), never on external RestPort (5001).
app.Use(async (context, next) =>
{
    var localPort = context.Connection.LocalPort;
    var isSoapPath = context.Request.Path.StartsWithSegments("/soap", StringComparison.OrdinalIgnoreCase);

    if (localPort != 0 && soapPort > 0 && soapPort != restPort)
    {
        if (isSoapPath && localPort != soapPort)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "INTERNAL_ENDPOINT_ONLY",
                message = "SOAP endpoint is internal-only. Access it via the internal SOAP port or kubectl port-forward."
            });
            return;
        }

        if (!isSoapPath && localPort == soapPort)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new
            {
                code = "SOAP_PORT_ONLY",
                message = "This internal port serves only /soap endpoints."
            });
            return;
        }
    }

    await next();
});

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", $"Events Booking API v1 (SCM-{assignmentConfig.AssignmentNumber})");
});

app.UseWebSockets();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapGet("/ws/bookings", (HttpContext context, BookingNotificationHub hub) => hub.HandleConnectionAsync(context))
    .RequireAuthorization();
app.MapGet("/", () => Results.Redirect("/swagger"));

app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<AvailabilitySoapService>(serviceOptions =>
    {
        serviceOptions.DebugBehavior.IncludeExceptionDetailInFaults = true;
    });
    serviceBuilder.ConfigureServiceHostBase<AvailabilitySoapService>(host =>
    {
        host.Description.Behaviors.Add(new UseRequestHeadersForMetadataAddressBehavior());
    });
    serviceBuilder.AddServiceEndpoint<AvailabilitySoapService, IAvailabilitySoapService>(
        new BasicHttpBinding(CoreWCF.Channels.BasicHttpSecurityMode.None),
        "/soap/availability");

    var metadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
    metadataBehavior.HttpGetEnabled = true;
});

app.Run();

public partial class Program;
