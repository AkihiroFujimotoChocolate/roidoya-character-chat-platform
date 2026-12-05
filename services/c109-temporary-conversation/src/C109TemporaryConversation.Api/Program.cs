// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using C109TemporaryConversation.Api.Contracts;
using C109TemporaryConversation.Api.Contracts.V0_2;
using C109TemporaryConversation.Api.Conversations;
using C109TemporaryConversation.Api.Conversations.Storage;
using C109TemporaryConversation.Api.Conversations.Storage.MongoDb;
using MongoDB.Driver;

var builder = WebApplication.CreateBuilder(args);
var connectionString = GetRequiredSetting(builder.Configuration, "MongoDB:ConnectionString");
var databaseName = GetRequiredSetting(builder.Configuration, "MongoDB:DatabaseName");

builder.Services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));
builder.Services.AddScoped<IConversationContractResolver, ConversationContractResolver>();
builder.Services.AddScoped<ConversationService>();
builder.Services.AddScoped<IConversationStore>(serviceProvider =>
    new MongoConversationStore(serviceProvider.GetRequiredService<IMongoClient>(), databaseName));
builder.Services.AddKeyedScoped<IGetCurrentConversation, GetCurrentConversation>("0.2");
builder.Services.AddKeyedScoped<IStartNewConversation, StartNewConversation>("0.2");
builder.Services.AddKeyedScoped<IGetConversationHistory, GetConversationHistory>("0.2");
builder.Services.AddKeyedScoped<IRecordConversationHistory, RecordConversationHistory>("0.2");

var app = builder.Build();
app.MapConversationEndpoints();
app.Run();

static string GetRequiredSetting(IConfiguration configuration, string key) =>
    configuration[key] is { } value && !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"Required configuration value '{key}' is missing.");

public partial class Program { }
