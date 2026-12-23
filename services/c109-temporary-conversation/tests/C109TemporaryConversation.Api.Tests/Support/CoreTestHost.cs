// SPDX-License-Identifier: MIT
// Temporary implementation for the Comic Market 109 (C109) exhibition. This service and the tests that verify its external behavior are planned to be deleted and rewritten in the next development phase.
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;
using Xunit.Abstractions;

namespace C109TemporaryConversation.Api.Tests.Support;

internal sealed record ObservedReply(int? StatusCode, JsonElement Body, Exception? Error);

internal sealed class CoreTestHost : IAsyncDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private const string Connection = "mongodb://sdk.invalid:27017/?replicaSet=c109";
    private const string RequestHeader = "X-C109-Test-Request";
    private readonly ITestApplication factory;
    private readonly ITestOutputHelper output;
    private readonly CancellationTokenSource stopStartup = new();
    private Task<HttpClient>? startup;
    private int requestNumber;
    private ResponseObservation? currentRequest;

    public CoreTestHost(ITestOutputHelper output, string caseId, string expectations)
    {
        this.output = output;
        var caseHash = SHA256.HashData(Encoding.UTF8.GetBytes(caseId));
        DatabaseName = "c109_test_" + Convert.ToHexString(caseHash[..8]);
        output.WriteLine($"{caseId}; MongoDB:DatabaseName={DatabaseName}; MongoDB:ConnectionString={Connection}");
        output.WriteLine($"Expected SDK collection={DatabaseName}.conversations");
        output.WriteLine(expectations);

        // The service's entry point can be internal or public. Select its assembly
        // without requiring a particular Program type or an application test hook.
        var entry = Assembly.Load("C109TemporaryConversation.Api").EntryPoint?.DeclaringType
            ?? throw new InvalidOperationException("The service assembly has no entry point.");
        factory = (ITestApplication)Activator.CreateInstance(typeof(Application<>).MakeGenericType(entry), this)!;
    }

    internal MongoProbe Probe { get; } = new();
    internal string DatabaseName { get; }

    internal async Task<ObservedReply> PostAsync(string operation, object request, SdkGate? gate = null,
        Action? observeAtStart = null)
    {
        startup ??= Task.Run(() => factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }));
        HttpClient client;
        try { client = await startup.WaitAsync(Limit); }
        catch (TimeoutException)
        {
            output.WriteLine("Timed out while starting the test host.");
            throw;
        }
        var path = "/core/v0.2/" + operation;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(request);
        var observation = new ResponseObservation((++requestNumber).ToString(System.Globalization.CultureInfo.InvariantCulture), gate, observeAtStart);
        currentRequest = observation;
        using var message = new HttpRequestMessage(HttpMethod.Post, path) { Content = new ByteArrayContent(bytes) };
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        message.Headers.Add(RequestHeader, observation.Id);
        output.WriteLine($"#{observation.Id} POST {path}; {message.Content.Headers.ContentType}; body(base64)={Convert.ToBase64String(bytes)}");
        int callStart = Probe.Calls.Count;
        int resultStart = Probe.Diagnostics.Count;
        using var cancel = new CancellationTokenSource();
        Task<HttpResponseMessage> send = client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancel.Token);
        string waitingFor = "SDK arrival or HTTP completion";
        try
        {
            if (gate is not null)
            {
                await Task.WhenAny(send, gate.Reached).WaitAsync(Limit);
                if (!gate.Reached.IsCompletedSuccessfully)
                {
                    // Preserve the application error when the request failed before calling the SDK.
                    using var early = await send;
                    waitingFor = "HTTP response body before SDK arrival";
                    output.WriteLine($"HTTP status={(int)early.StatusCode}");
                    var earlyBody = await early.Content.ReadAsByteArrayAsync(cancel.Token).WaitAsync(Limit);
                    output.WriteLine($"HTTP {(int)early.StatusCode}; body={Encoding.UTF8.GetString(earlyBody)}");
                    throw new InvalidOperationException($"HTTP {(int)early.StatusCode} arrived before the expected SDK call.");
                }
                gate.Release();
            }

            waitingFor = "HTTP response headers";
            HttpResponseMessage response;
            try
            {
                response = await send.WaitAsync(Limit);
            }
            catch (Exception ex) when (gate is not null && gate.ResultTask.IsFaulted && CausedBy(ex, gate.Failure))
            {
                Assert.True(observation.StatusAtStart != 200, "A normal response started before the failed commit.");
                output.WriteLine($"HTTP response not received; commit exception: {ex}");
                return new(null, default, ex);
            }
            using (response)
            {
                waitingFor = "HTTP response body";
                int status = (int)response.StatusCode;
                output.WriteLine($"HTTP status={status}");
                byte[] body;
                try { body = await response.Content.ReadAsByteArrayAsync(cancel.Token).WaitAsync(Limit); }
                catch (Exception ex) when (status != 200 && gate?.ResultTask.IsFaulted == true && CausedBy(ex, gate.Failure))
                {
                    Assert.Equal<int?>(status, observation.StatusAtStart);
                    output.WriteLine($"HTTP body ended with the injected commit failure: {ex}");
                    return new(status, default, ex);
                }
                output.WriteLine($"HTTP {status}; body={Encoding.UTF8.GetString(body)}");
                Assert.Equal<int?>(status, observation.StatusAtStart);
                if (status == 200 && gate is not null)
                    Assert.True(observation.SucceededAtStart, "HTTP 200 started before the SDK returned a successful result.");

                if (status != 200) return new(status, default, null);
                using var document = JsonDocument.Parse(body);
                return new(status, document.RootElement.Clone(), null);
            }
        }
        catch (Exception ex)
        {
            output.WriteLine($"#{observation.Id} while waiting for {waitingFor}: {ex}");
            throw;
        }
        finally
        {
            gate?.Cancel();
            cancel.Cancel();
            if (!send.IsCompleted)
            {
                // A timed-out request can still own a response or fault after cancellation.
                try { using var late = await send.WaitAsync(Limit); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                catch (Exception cleanup) { output.WriteLine($"HTTP cleanup: {cleanup}"); }
            }
            currentRequest = null;
            foreach (var call in Probe.Calls.Skip(callStart))
                output.WriteLine($"SDK {call.Kind} db={call.Database} collection={call.Collection} transaction={call.Transaction} " +
                    $"filter={call.Filter} sort={call.Sort} limit={call.Limit} skip={call.Skip} projection={call.Projection} update={call.Update} upsert={call.Upsert} " +
                    $"documents=[{string.Join(", ", call.Documents)}]");
            foreach (var result in Probe.Diagnostics.Skip(resultStart)) output.WriteLine(result);
            output.WriteLine($"#{observation.Id} OnStarting HTTP={observation.StatusAtStart}; SDK task at OnStarting={observation.StateAtStart}; final={gate?.ResultTask.Status}");
        }
    }

    private static bool CausedBy(Exception error, Exception expected)
    {
        if (ReferenceEquals(error, expected)) return true;
        if (error is AggregateException aggregate)
            return aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(e => CausedBy(e, expected));
        return error.InnerException is { } cause && CausedBy(cause, expected);
    }

    public async ValueTask DisposeAsync()
    {
        async Task StopAsync()
        {
            try
            {
                await stopStartup.CancelAsync();
                // CreateHost releases its caller on cancellation. Let CreateClient finish
                // touching the factory's client list before disposing those clients.
                if (startup is not null) await startup;
            }
            catch (Exception) when (startup?.IsFaulted == true || startup?.IsCanceled == true)
            {
                // PostAsync has already reported the startup failure.
            }
            finally
            {
                try { await factory.DisposeAsync(); }
                finally { stopStartup.Dispose(); }
            }
        }
        try { await Task.Run(StopAsync).WaitAsync(Limit); }
        catch (TimeoutException) { output.WriteLine("Timed out while stopping the test host."); throw; }
    }

    private sealed class ResponseObservation(string id, SdkGate? gate, Action? observeAtStart)
    {
        internal string Id => id;
        internal int? StatusAtStart { get; private set; }
        internal TaskStatus? StateAtStart { get; private set; }
        internal bool SucceededAtStart => StateAtStart == TaskStatus.RanToCompletion;

        internal Task Record(HttpResponse response)
        {
            StateAtStart = gate?.ResultTask.Status;
            StatusAtStart = response.StatusCode;
            observeAtStart?.Invoke();
            return Task.CompletedTask;
        }
    }

    private sealed class ResponseFilter(CoreTestHost host) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                var observed = host.currentRequest;
                if (observed is not null && context.Request.Headers[RequestHeader] == observed.Id)
                    context.Response.OnStarting(() => observed.Record(context.Response));
                return nextMiddleware(context);
            });
            next(app);
        };
    }

    private interface ITestApplication : IAsyncDisposable
    {
        HttpClient CreateClient(WebApplicationFactoryClientOptions options);
    }

    private sealed class Application<TEntry>(CoreTestHost test) : WebApplicationFactory<TEntry>, ITestApplication
        where TEntry : class
    {
        private readonly Dictionary<string, string?> settings = new()
        {
            ["MongoDB:ConnectionString"] = Connection,
            ["MongoDB:DatabaseName"] = test.DatabaseName
        };

        private Task hostCreation = Task.CompletedTask;

        public override async ValueTask DisposeAsync()
        {
            try { await base.DisposeAsync(); }
            finally { await hostCreation; }
        }

        protected override IHost CreateHost(IHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(settings));
            // Build has no cancellation parameter. Transfer ownership only if this
            // factory is still starting; a host built after timeout is disposed here.
            var token = test.stopStartup.Token;
            var ready = new TaskCompletionSource<IHost>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = token.Register(() => ready.TrySetCanceled(token));
            hostCreation = Task.Run(async () =>
            {
                IHost? host = null;
                try
                {
                    token.ThrowIfCancellationRequested();
                    host = builder.Build();
                    token.ThrowIfCancellationRequested();
                    await host.StartAsync(token);
                    if (ready.TrySetResult(host)) host = null;
                }
                catch (Exception error) { ready.TrySetException(error); }
                finally
                {
                    if (host is not null)
                    {
                        try { host.Services.GetService<IHostApplicationLifetime>()?.StopApplication(); }
                        finally { host.Dispose(); }
                    }
                }
            });
            return ready.Task.GetAwaiter().GetResult();
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IMongoClient>();
                services.AddSingleton<IMongoClient>(test.Probe.Client);
                services.Insert(0, ServiceDescriptor.Singleton<IStartupFilter>(new ResponseFilter(test)));
            });
        }
    }
}
