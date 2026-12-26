"""The ASP.NET Core + SQL Server adapter. Writes one feature per record, with only the confirmed operations."""

from dataclasses import dataclass
from importlib.resources import files
from typing import Any

from .blueprint import Blueprint, Entity, EntityField
from .files import read_tree

TEMPLATE = files(__package__).joinpath("templates", "aspnetcore")
SIGNED_IN = {"authenticated", "owner"}

TYPES = {
    "string": "string",
    "text": "string",
    "email": "string",
    "url": "string",
    "integer": "int",
    "decimal": "decimal",
    "boolean": "bool",
    "date": "DateOnly",
    "datetime": "DateTime",
}
MAX_LENGTHS = {"string": 200, "text": 4000, "email": 254, "url": 2000}
SAMPLES = {
    "string": '"Sample"',
    "text": '"Sample text"',
    "email": '"person@example.test"',
    "url": '"https://example.test/"',
    "integer": "3",
    "decimal": "12.5m",
    "boolean": "true",
    "date": "new DateOnly(2026, 1, 31)",
    "datetime": "new DateTime(2026, 1, 31, 10, 30, 0, DateTimeKind.Utc)",
}


def plural(name: str) -> str:
    if name.endswith("y") and name[-2:-1] not in "aeiou":
        return name[:-1] + "ies"
    return name + ("es" if name.endswith(("s", "x", "ch", "sh")) else "s")


def needs_accounts(blueprint: Blueprint) -> bool:
    return any(item.access in SIGNED_IN for item in blueprint.api.operations) or any(
        (item.target_id or "").startswith("identity:") for item in blueprint.interactions
    )


@dataclass(frozen=True)
class Record:
    """An entity with the names and rules that its files share."""

    entity: Entity
    operations: dict[str, str]
    path: str

    @property
    def name(self) -> str:
        return self.entity.name

    @property
    def names(self) -> str:
        return plural(self.entity.name)

    @property
    def is_owned(self) -> bool:
        return "owner" in self.operations.values()

    @property
    def is_open(self) -> bool:
        return all(access == "anonymous" for access in self.operations.values())

    @property
    def writes(self) -> bool:
        return bool({"create", "update"} & self.operations.keys())


def pascal(field: EntityField) -> str:
    return field.name[0].upper() + field.name[1:]


def property_type(field: EntityField) -> str:
    """Yes-or-no fields are never empty: not ticked means no."""
    optional = not field.required and field.type != "boolean"
    return TYPES[field.type] + ("?" if optional else "")


def find_records(blueprint: Blueprint) -> list[Record]:
    records = []
    for entity in blueprint.data_model.entities:
        operations = [item for item in blueprint.api.operations if item.entity_id == entity.id]
        path = operations[0].path.removesuffix("/{id}") if operations else ""
        records.append(Record(entity, {item.action: item.access for item in operations}, path))
    return records


def write_entity(record: Record) -> str:
    owner = [
        "    /// <summary>The person who created the record. Nobody else can see it.</summary>",
        "    public Guid OwnerId { get; set; }",
        "",
    ]
    lines = [
        "namespace App.Domain.Entities;",
        "",
        f"public sealed class {record.name}",
        "{",
        "    public Guid Id { get; set; } = Guid.CreateVersion7();",
        "",
        *(owner if record.is_owned else []),
    ]
    for field in record.entity.fields:
        required = "required " if field.required and TYPES[field.type] == "string" else ""
        lines += [f"    public {required}{property_type(field)} {pascal(field)} {{ get; set; }}", ""]
    return "\n".join(
        [
            *lines,
            "    public DateTime CreatedAtUtc { get; set; }",
            "",
            "    public byte[] RowVersion { get; set; } = [];",
            "}",
            "",
        ]
    )


def write_service(record: Record) -> str:
    name, fields = record.name, record.entity.fields
    owned = record.is_owned
    filtered = "database.Records.Where(record => record.OwnerId == user.Id)" if owned else "database.Records"
    source = filtered.replace("database.Records", f"database.{record.names}")
    dependencies = [
        "IAppDbContext database",
        *(["ICurrentUser user"] if owned else []),
        *(["TimeProvider clock"] if "create" in record.operations else []),
    ]
    dto_fields = [
        "Guid Id",
        *(f"{property_type(field)} {pascal(field)}" for field in fields),
        "DateTime CreatedAtUtc",
        "string RowVersion",
    ]
    lines = [
        "using App.Application.Common;",
        *(
            ["using Microsoft.EntityFrameworkCore;"]
            if {"list", "get", "update", "delete"} & record.operations.keys()
            else []
        ),
        f"using {name} = App.Domain.Entities.{name};",
        "",
        f"namespace App.Application.{record.names};",
        "",
        f"public sealed record {name}Dto(",
        ",\n".join(f"    {item}" for item in dto_fields) + ");",
        "",
    ]
    if record.writes:
        inputs = [f"{TYPES[field.type]}? {pascal(field)}" for field in fields]
        if "update" in record.operations:
            inputs.append("string? RowVersion = null")
        lines += [
            "/// <summary>Everything is optional here, so that missing values get a clear message.</summary>",
            f"public sealed record {name}Input(",
            ",\n".join(f"    {item}" for item in inputs) + ");",
            "",
        ]
    lines += [f"public sealed class {name}Service({', '.join(dependencies)})", "{"]
    methods: list[list[str]] = []
    if "list" in record.operations:
        methods.append(
            [
                f"    public async Task<PagedResult<{name}Dto>> ListAsync(int page, int pageSize, CancellationToken cancellationToken)",
                "    {",
                f"        var result = await {source}",
                "            .AsNoTracking()",
                "            .OrderByDescending(record => record.CreatedAtUtc)",
                "            .ThenBy(record => record.Id)",
                "            .ToPageAsync(page, pageSize, cancellationToken);",
                f"        return new PagedResult<{name}Dto>([.. result.Items.Select(ToDto)], result.Page, result.PageSize, result.TotalCount);",
                "    }",
            ]
        )
    if "get" in record.operations:
        methods.append(
            [
                f"    public async Task<{name}Dto> GetAsync(Guid id, CancellationToken cancellationToken) =>",
                "        ToDto(await FindAsync(id, cancellationToken));",
            ]
        )
    if "create" in record.operations:
        assignments = [f"            {pascal(field)} = {checked(field)}," for field in fields]
        methods.append(
            [
                f"    public async Task<{name}Dto> CreateAsync({name}Input input, CancellationToken cancellationToken)",
                "    {",
                "        var values = Check(input);",
                f"        var record = new {name}",
                "        {",
                *(["            OwnerId = user.Id,"] if owned else []),
                *assignments,
                "            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,",
                "        };",
                f"        database.{record.names}.Add(record);",
                "        await database.SaveChangesAsync(cancellationToken);",
                "        return ToDto(record);",
                "    }",
            ]
        )
    if "update" in record.operations:
        methods.append(
            [
                f"    public async Task<{name}Dto> UpdateAsync(Guid id, {name}Input input, CancellationToken cancellationToken)",
                "    {",
                "        var values = Check(input);",
                "        var record = await FindAsync(id, cancellationToken);",
                "        if (input.RowVersion != Convert.ToBase64String(record.RowVersion))",
                "        {",
                "            throw new RecordChangedException();",
                "        }",
                "",
                *(f"        record.{pascal(field)} = {checked(field)};" for field in fields),
                "        await database.SaveChangesAsync(cancellationToken);",
                "        return ToDto(record);",
                "    }",
            ]
        )
    if "delete" in record.operations:
        methods.append(
            [
                "    public async Task DeleteAsync(Guid id, CancellationToken cancellationToken)",
                "    {",
                f"        database.{record.names}.Remove(await FindAsync(id, cancellationToken));",
                "        await database.SaveChangesAsync(cancellationToken);",
                "    }",
            ]
        )
    if record.writes:
        methods.append(
            [
                f"    private static {name}Input Check({name}Input input)",
                "    {",
                "        var checker = new InputChecker();",
                "        var values = input with",
                "        {",
                *(f"            {pascal(field)} = {check_call(field)}," for field in fields),
                "        };",
                "        checker.ThrowIfInvalid();",
                "        return values;",
                "    }",
            ]
        )
    if {"list", "get", "create", "update"} & record.operations.keys():
        methods.append(
            [
                f"    private static {name}Dto ToDto({name} record) => new(",
                ",\n".join(
                    f"        {item}"
                    for item in [
                        "record.Id",
                        *(f"record.{pascal(field)}" for field in fields),
                        "record.CreatedAtUtc",
                        "Convert.ToBase64String(record.RowVersion)",
                    ]
                )
                + ");",
            ]
        )
    if {"get", "update", "delete"} & record.operations.keys():
        methods.append(
            [
                f"    private async Task<{name}> FindAsync(Guid id, CancellationToken cancellationToken) =>",
                f"        await {source}.FirstOrDefaultAsync(record => record.Id == id, cancellationToken)",
                "        ?? throw new RecordNotFoundException();",
            ]
        )
    body = "\n\n".join("\n".join(method) for method in methods)
    return "\n".join([*lines, body, "}", ""])


def check_call(field: EntityField) -> str:
    required = "true" if field.required else "false"
    arguments = f'input.{pascal(field)}, "{field.name}", required: {required}'
    if field.type in ("string", "text"):
        return f"checker.Text({arguments}, {MAX_LENGTHS[field.type]})"
    if field.type == "boolean":
        return f"input.{pascal(field)} ?? false"
    return f"checker.{ {'email': 'Email', 'url': 'Url', 'decimal': 'Decimal'}.get(field.type, 'Value') }({arguments})"


def checked(field: EntityField) -> str:
    """The value after checking. Required values cannot be missing any more."""
    value = f"values.{pascal(field)}"
    if TYPES[field.type] == "string":
        return value + ("!" if field.required else "")
    return value + ("!.Value" if field.required or field.type == "boolean" else "")


def write_endpoints(record: Record) -> str:
    name, service = record.name, f"{record.name}Service service"
    lines = [
        "using App.Application.Common;",
        f"using App.Application.{record.names};",
        "",
        "namespace App.Api.Endpoints;",
        "",
        f"public static class {name}Endpoints",
        "{",
        f"    public static void Map{record.names}(this IEndpointRouteBuilder app)",
        "    {",
        f'        var group = app.MapGroup("{record.path}").WithTags("{record.names}");',
    ]
    handlers = {
        "list": (
            f'group.MapGet("/", async ({service}, CancellationToken token, int page = 1, int pageSize = 50) =>',
            ["    TypedResults.Ok(await service.ListAsync(page, pageSize, token)))"],
            f"List{record.names}",
        ),
        "get": (
            f'group.MapGet("/{{id:guid}}", async (Guid id, {service}, CancellationToken token) =>',
            ["    TypedResults.Ok(await service.GetAsync(id, token)))"],
            f"Get{name}",
        ),
        "create": (
            f'group.MapPost("/", async ({name}Input input, {service}, CancellationToken token) =>',
            [
                "{",
                "    var created = await service.CreateAsync(input, token);",
                f'    return TypedResults.Created($"{record.path}/{{created.Id}}", created);',
                "})",
            ],
            f"Create{name}",
        ),
        "update": (
            f'group.MapPut("/{{id:guid}}", async (Guid id, {name}Input input, {service}, CancellationToken token) =>',
            ["    TypedResults.Ok(await service.UpdateAsync(id, input, token)))"],
            f"Update{name}",
        ),
        "delete": (
            f'group.MapDelete("/{{id:guid}}", async (Guid id, {service}, CancellationToken token) =>',
            ["{", "    await service.DeleteAsync(id, token);", "    return TypedResults.NoContent();", "})"],
            f"Delete{name}",
        ),
    }
    for action, (opening, body, endpoint_name) in handlers.items():
        if action in record.operations:
            access = (
                "AllowAnonymous()" if record.operations[action] == "anonymous" else "RequireAuthorization()"
            )
            body = [*body[:-1], f'{body[-1]}.{access}.WithName("{endpoint_name}");']
            lines += [f"        {line}" for line in [opening, *body]]
    text = "\n".join([*lines, "    }", "}", ""])
    return text if "PagedResult" in text else text.replace("using App.Application.Common;\n", "")


def write_context_interface(records: list[Record]) -> str:
    return "\n".join(
        [
            "using App.Domain.Entities;",
            "using Microsoft.EntityFrameworkCore;",
            "",
            "namespace App.Application.Common;",
            "",
            "public interface IAppDbContext",
            "{",
            *(f"    DbSet<{qualified(record)}> {record.names} {{ get; }}\n" for record in records),
            "    Task<int> SaveChangesAsync(CancellationToken cancellationToken);",
            "}",
            "",
        ]
    ).replace("using App.Domain.Entities;\n", "")


def qualified(record: Record) -> str:
    """Full names avoid clashes with .NET types, such as a record called Version."""
    return f"Domain.Entities.{record.name}"


def write_context(records: list[Record], accounts: bool) -> str:
    base = "IdentityUserContext<AppUser, Guid>(options)" if accounts else "DbContext(options)"
    usings = [
        "using App.Application.Common;",
        *(
            [
                "using App.Infrastructure.Accounts;",
                "using Microsoft.AspNetCore.Identity;",
                "using Microsoft.AspNetCore.Identity.EntityFrameworkCore;",
            ]
            if accounts
            else []
        ),
        "using Microsoft.EntityFrameworkCore;",
        "using Microsoft.EntityFrameworkCore.Storage.ValueConversion;",
    ]
    account_tables = [
        "        builder.Entity<AppUser>(user =>",
        "        {",
        '            user.ToTable("AccountUsers");',
        "            user.Property(entity => entity.DisplayName).HasMaxLength(AppUser.DisplayNameMaxLength);",
        "        });",
        '        builder.Entity<IdentityUserClaim<Guid>>().ToTable("AccountClaims");',
        '        builder.Entity<IdentityUserLogin<Guid>>().ToTable("AccountLogins");',
        '        builder.Entity<IdentityUserToken<Guid>>().ToTable("AccountTokens");',
    ]
    blocks: list[str] = []
    for record in records:
        lines = [
            f"        builder.Entity<{qualified(record)}>(record =>",
            "        {",
            f'            record.ToTable("{record.names}");',
            "            record.Property(entity => entity.Id).ValueGeneratedNever();",
        ]
        for field in record.entity.fields:
            if field.type in MAX_LENGTHS:
                lines.append(
                    f"            record.Property(entity => entity.{pascal(field)}).HasMaxLength({MAX_LENGTHS[field.type]});"
                )
            elif field.type == "decimal":
                lines.append(
                    f"            record.Property(entity => entity.{pascal(field)}).HasPrecision(18, 2);"
                )
        lines.append("            record.Property(entity => entity.RowVersion).IsRowVersion();")
        if record.is_owned:
            lines += [
                "            record.HasIndex(entity => new { entity.OwnerId, entity.CreatedAtUtc });",
                "            record.HasOne<AppUser>().WithMany().HasForeignKey(entity => entity.OwnerId).OnDelete(DeleteBehavior.Cascade);",
            ]
        else:
            lines.append("            record.HasIndex(entity => entity.CreatedAtUtc);")
        blocks.append("\n".join([*lines, "        });"]))
    return "\n".join(
        [
            *usings,
            "",
            "namespace App.Infrastructure.Persistence;",
            "",
            "public sealed class AppDbContext(DbContextOptions<AppDbContext> options)",
            f"    : {base}, IAppDbContext",
            "{",
            *(
                f"    public DbSet<{qualified(record)}> {record.names} => Set<{qualified(record)}>();\n"
                for record in records
            ),
            "    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>",
            "        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();",
            "",
            "    protected override void OnModelCreating(ModelBuilder builder)",
            "    {",
            "        base.OnModelCreating(builder);",
            *(account_tables if accounts else []),
            *blocks,
            "    }",
            "",
            "    /// <summary>SQL Server does not store whether a time is UTC, so times are converted and marked.</summary>",
            "    private sealed class UtcConverter() : ValueConverter<DateTime, DateTime>(",
            "        value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,",
            "        value => DateTime.SpecifyKind(value, DateTimeKind.Utc));",
            "}",
            "",
        ]
    )


def write_program(records: list[Record], accounts: bool) -> str:
    return "\n".join(
        [
            *(["using App.Api.Accounts;"] if accounts else []),
            *(["using App.Api.Endpoints;"] if any(record.operations for record in records) else []),
            "using App.Api.Http;",
            "using App.Application.Common;",
            *(
                f"using App.Application.{record.names};"
                for record in sorted(records, key=lambda item: item.names)
                if record.operations
            ),
            "using App.Infrastructure.Persistence;",
            "using Microsoft.EntityFrameworkCore;",
            "",
            "var builder = WebApplication.CreateBuilder(args);",
            "builder.WebHost.ConfigureKestrel(options =>",
            "{",
            "    options.AddServerHeader = false;",
            "    options.Limits.MaxRequestBodySize = 1024 * 1024;",
            "});",
            "",
            'var connection = builder.Configuration.GetConnectionString("App")',
            '    ?? throw new InvalidOperationException("Set ConnectionStrings__App to the SQL Server connection string.");',
            "builder.Services.AddDbContext<AppDbContext>(options =>",
            "    options.UseSqlServer(connection, server => server.EnableRetryOnFailure()));",
            "builder.Services.AddScoped<IAppDbContext>(services => services.GetRequiredService<AppDbContext>());",
            "builder.Services.AddSingleton(TimeProvider.System);",
            "builder.Services.AddHttpContextAccessor();",
            "builder.Services.AddScoped<ICurrentUser, CurrentUser>();",
            *(
                f"builder.Services.AddScoped<{record.name}Service>();"
                for record in records
                if record.operations
            ),
            "builder.Services.AddProblemDetails();",
            "builder.Services.AddExceptionHandler<ErrorHandler>();",
            "builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);",
            "builder.Services.AddHealthChecks();",
            "builder.Services.AddOpenApi();",
            *(["builder.AddAccounts();"] if accounts else []),
            "",
            "var app = builder.Build();",
            "app.UseExceptionHandler();",
            "app.UseStatusCodePages();",
            "if (app.Environment.IsProduction())",
            "{",
            "    app.UseHsts();",
            "    app.UseHttpsRedirection();",
            "}",
            "",
            "app.UseClientHeader();",
            *(
                ["app.UseRateLimiter();", "app.UseAuthentication();", "app.UseAuthorization();"]
                if accounts
                else []
            ),
            "",
            'app.MapHealthChecks("/health")' + (".AllowAnonymous();" if accounts else ";"),
            "if (app.Environment.IsDevelopment())",
            "{",
            "    app.MapOpenApi()" + (".AllowAnonymous();" if accounts else ";"),
            "}",
            "",
            *(["app.MapAccounts();"] if accounts else []),
            *(f"app.Map{record.names}();" for record in records if record.operations),
            "",
            'if (app.Configuration.GetValue("Database:MigrateOnStartup", false))',
            "{",
            "    await using var scope = app.Services.CreateAsyncScope();",
            "    await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.MigrateAsync();",
            "}",
            "",
            "await app.RunAsync();",
            "",
            "public partial class Program;",
            "",
        ]
    )


def write_tests(record: Record, accounts: bool) -> str:
    name, fields, operations = record.name, record.entity.fields, record.operations
    signed_in = accounts and not record.is_open
    client = (
        "var (client, userId) = await app.CreateSignedInAsync();"
        if signed_in and record.is_owned
        else (
            "var (client, _) = await app.CreateSignedInAsync();"
            if signed_in
            else "var client = app.CreateClient();"
        )
    )
    owner = ["            OwnerId = ownerId,"] if record.is_owned else []
    owner_argument = "userId" if record.is_owned else ""
    values = ", ".join(f"{field.name} = {SAMPLES[field.type]}" for field in fields)
    text_field = next((field for field in fields if field.type == "string"), None)
    lines = [
        f"using {name} = App.Domain.Entities.{name};",
        "",
        "namespace App.Tests;",
        "",
        "[Collection(AppCollection.Name)]",
        f"public sealed class {name}Tests(AppFixture app)",
        "{",
    ]
    tests: list[list[str]] = []
    if "create" in operations:
        body = [
            f"        {client}",
            f"        var (status, body) = await client.SendAsync(HttpMethod.Post, Url, new {{ {values} }});",
            "        Assert.Equal(201, status);",
        ]
        if text_field:
            body.append(f'        Assert.Equal("Sample", body!["{text_field.name}"]!.ToString());')
        if "list" in operations:
            body += [
                '        var list = await client.SendAsync(HttpMethod.Get, $"{Url}?pageSize=100");',
                '        Assert.Contains(list.Body!["items"]!.AsArray(), item => item!["id"]!.ToString() == body!["id"]!.ToString());',
            ]
        tests.append(
            ["    [Fact]", "    public async Task Created_records_are_saved()", "    {", *body, "    }"]
        )
        required = [field for field in fields if field.required and field.type != "boolean"]
        invalid = next((field for field in fields if field.type in ("email", "url")), None)
        if required or invalid:
            sent = "" if required else f' {invalid.name} = "not valid" ' if invalid else ""
            expected = [field.name for field in required] or [invalid.name if invalid else ""]
            tests.append(
                [
                    "    [Fact]",
                    "    public async Task Invalid_values_are_explained()",
                    "    {",
                    f"        {client.replace('userId', '_')}",
                    f"        var (status, body) = await client.SendAsync(HttpMethod.Post, Url, new {{{sent or ' '}}});",
                    "        Assert.Equal(400, status);",
                    *(f'        Assert.NotNull(body!["errors"]!["{item}"]);' for item in expected),
                    "    }",
                ]
            )
    single = [action for action in ("get", "update", "delete") if action in operations]
    if single:
        body = [f"        {client}", f'        var url = $"{{Url}}/{{await SaveAsync({owner_argument})}}";']
        if "get" in operations:
            body += [
                "        var (status, body) = await client.SendAsync(HttpMethod.Get, url);",
                "        Assert.Equal(200, status);",
            ]
        if "update" in operations and "get" in operations:
            body += [
                f'        var change = new {{ {values}, rowVersion = body!["rowVersion"]!.ToString() }};',
                "        Assert.Equal(200, (await client.SendAsync(HttpMethod.Put, url, change)).Status);",
            ]
        if "update" in operations:
            body += [
                f'        var outdated = new {{ {values}, rowVersion = "outdated" }};',
                "        Assert.Equal(409, (await client.SendAsync(HttpMethod.Put, url, outdated)).Status);",
            ]
        if "delete" in operations:
            body += [
                "        Assert.Equal(204, (await client.SendAsync(HttpMethod.Delete, url)).Status);",
                "        Assert.Equal(404, (await client.SendAsync(HttpMethod.Delete, url)).Status);",
            ]
        tests.append(
            ["    [Fact]", "    public async Task Single_records_can_be_used()", "    {", *body, "    }"]
        )
    methods = {"list": "Get", "get": "Get", "create": "Post", "update": "Put", "delete": "Delete"}
    private = [(action, methods[action]) for action, access in operations.items() if access in SIGNED_IN]
    if private:
        cases = [
            f'    [InlineData("{method.upper()}", "{"" if action in ("list", "create") else "/7f3f8a52-6f0a-4a35-9d52-0f5c0a2f4e11"}")]'
            for action, method in private
        ]
        tests.append(
            [
                "    [Theory]",
                *cases,
                "    public async Task Strangers_are_refused(string method, string suffix)",
                "    {",
                '        var body = method is "POST" or "PUT" ? new { } : null;',
                "        var (status, _) = await app.CreateClient().SendAsync(new HttpMethod(method), Url + suffix, body);",
                "        Assert.Equal(401, status);",
                "    }",
            ]
        )
    if record.is_owned and ({"list", *single} & operations.keys()):
        body = [
            "        var (_, ownerId) = await app.CreateSignedInAsync();",
            "        var id = await SaveAsync(ownerId);",
            "        var (stranger, _) = await app.CreateSignedInAsync();",
        ]
        if "list" in operations:
            body += [
                "        var list = await stranger.SendAsync(HttpMethod.Get, Url);",
                '        Assert.Equal(0, list.Body!["totalCount"]!.GetValue<int>());',
            ]
        for action in ("get", "delete"):
            if action in operations:
                body.append(
                    f'        Assert.Equal(404, (await stranger.SendAsync(HttpMethod.{methods[action]}, $"{{Url}}/{{id}}")).Status);'
                )
        if "update" in operations:
            body.append(
                f'        Assert.Equal(404, (await stranger.SendAsync(HttpMethod.Put, $"{{Url}}/{{id}}", new {{ {values} }})).Status);'
            )
        if not any("{id}" in line for line in body):
            body[1] = "        await SaveAsync(ownerId);"
        tests.append(
            [
                "    [Fact]",
                "    public async Task People_see_only_their_own_records()",
                "    {",
                *body,
                "    }",
            ]
        )
    if any("SaveAsync(" in line for test in tests for line in test):
        tests.append(
            [
                f"    private Task<Guid> SaveAsync({'Guid ownerId' if record.is_owned else ''}) => app.SaveAsync(",
                f"        new {name}",
                "        {",
                *owner,
                *(f"            {pascal(field)} = {SAMPLES[field.type]}," for field in fields),
                "            CreatedAtUtc = DateTime.UtcNow,",
                "        },",
                "        record => record.Id);",
            ]
        )
    if not tests:
        return ""
    body_text = "\n\n".join("\n".join(test) for test in tests)
    return "\n".join([*lines, f'    private const string Url = "{record.path}";', "", body_text, "}", ""])


def generate(blueprint: Blueprint) -> dict[str, str]:
    accounts = needs_accounts(blueprint)
    records = find_records(blueprint)
    template = read_tree(TEMPLATE)
    output: dict[str, Any] = {}
    for path, content in template.items():
        if path.startswith("identity/"):
            if accounts:
                output[path.removeprefix("identity/")] = content
        else:
            output[{"gitignore": ".gitignore", "editorconfig": ".editorconfig"}.get(path, path)] = content
    output["src/App.Application/Common/IAppDbContext.cs"] = write_context_interface(records)
    output["src/App.Infrastructure/Persistence/AppDbContext.cs"] = write_context(records, accounts)
    output["src/App.Api/Program.cs"] = write_program(records, accounts)
    for record in records:
        output[f"src/App.Domain/Entities/{record.name}.cs"] = write_entity(record)
        if record.operations:
            output[f"src/App.Application/{record.names}/{record.name}Service.cs"] = write_service(record)
            output[f"src/App.Api/Endpoints/{record.name}Endpoints.cs"] = write_endpoints(record)
            if tests := write_tests(record, accounts):
                output[f"tests/App.Tests/{record.name}Tests.cs"] = tests
    return output
