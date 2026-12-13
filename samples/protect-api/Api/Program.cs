// An API that checks the access tokens it receives. Run: dotnet run (listens on http://localhost:5100)

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls("http://localhost:5100");

builder.Services.AddControllers();
builder.Services.AddProblemDetails();   // errors as small JSON documents instead of empty bodies
builder.Services.AddSingleton<OrderStore>();

// Needed only because a browser app calls this API from another origin.
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy =>
    policy.WithOrigins("http://localhost:7890").WithHeaders("authorization", "content-type").AllowAnyMethod()));

builder.AddTokenAuthentication();   // Authentication.cs: who is calling?
builder.AddOrderPolicies();         // Authorization/Policies.cs: what may they do?

var app = builder.Build();

// The order matters. Each step sees only what the steps before it did.
app.UseExceptionHandler();      // turns an unexpected error into a 500 without the details
app.UseStatusCodePages();       // gives a 401 or 403 a body, like the one an error above gets
app.UseCors();                  // before authentication, or the browser's pre-flight request gets a 401
app.UseAuthentication();        // reads the token and sets HttpContext.User
app.UseMiddleware<CallerLogMiddleware>();   // after authentication, so it knows who called
app.UseAuthorization();         // applies the attributes and the fallback policy

app.MapControllers();
app.Run();
