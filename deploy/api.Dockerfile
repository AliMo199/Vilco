# Build from the root of the repository: docker build -f deploy/api.Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /source
COPY . .
RUN dotnet publish src/platform/Vilco.Api -c Release -o /app -p:RestoreLockedMode=true
RUN mkdir /keys

# No shell, no package manager, no root.
FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute-chiseled-extra
WORKDIR /app
COPY --from=build /app .
COPY --from=build --chown=1654:1654 /keys /keys
ENV DataProtection__KeysDirectory=/keys
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "Vilco.Api.dll"]
