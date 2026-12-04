using System;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using FundingRadar.Infrastructure.Data;
using FundingRadar.Api.HostedServices;
using FundingRadar.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// 1. Databas (Postgres)
var conn = builder.Configuration.GetConnectionString("DefaultConnection");
builder.Services.AddDbContext<AppDbContext>(options => 
    options.UseNpgsql(conn));

// 2. Backend Services
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Bakgrundstjänst för att hitta utlysningar
builder.Services.AddSingleton<DiscoveryWorker>();
builder.Services.AddHostedService(services => services.GetRequiredService<DiscoveryWorker>());
builder.Services.AddHttpClient<VinnovaImporter>(client =>
{
    client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
    client.Timeout = TimeSpan.FromMinutes(3);
});

// Matchningstjänst
builder.Services.AddScoped<MatchingService>();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();
app.UseAuthorization();
app.MapControllers();

app.Run();
