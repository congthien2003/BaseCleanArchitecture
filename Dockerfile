# Build and publish the WebAPI with its referenced projects.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY . .
RUN dotnet publish "src/BaseCleanArchitecture.WebAPI/BaseCleanArchitecture.WebAPI.csproj" \
    --configuration Release \
    --output /app/publish \
    /p:UseAppHost=false

# One-shot image that applies the EF Core migrations.
FROM build AS migrate
RUN dotnet tool install dotnet-ef --version 10.0.14 --tool-path /tools
ENTRYPOINT ["/tools/dotnet-ef", "database", "update", \
    "--project", "src/BaseCleanArchitecture.Persistence", \
    "--startup-project", "src/BaseCleanArchitecture.WebAPI", \
    "--configuration", "Release", "--no-build"]

    # Run the published application on the ASP.NET Core runtime.
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "BaseCleanArchitecture.WebAPI.dll"]
