FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props SmartOB.slnx ./
COPY src/SmartOB.SharedKernel/SmartOB.SharedKernel.csproj src/SmartOB.SharedKernel/
COPY src/SmartOB.Infrastructure/SmartOB.Infrastructure.csproj src/SmartOB.Infrastructure/
COPY src/Modules/SmartOB.Modules.Tenancy/SmartOB.Modules.Tenancy.csproj src/Modules/SmartOB.Modules.Tenancy/
COPY src/Modules/SmartOB.Modules.Identity/SmartOB.Modules.Identity.csproj src/Modules/SmartOB.Modules.Identity/
COPY src/Modules/SmartOB.Modules.AiProviders/SmartOB.Modules.AiProviders.csproj src/Modules/SmartOB.Modules.AiProviders/
COPY src/Modules/SmartOB.Modules.Stores/SmartOB.Modules.Stores.csproj src/Modules/SmartOB.Modules.Stores/
COPY src/Modules/SmartOB.Modules.Orders/SmartOB.Modules.Orders.csproj src/Modules/SmartOB.Modules.Orders/
COPY src/SmartOB.Api/SmartOB.Api.csproj src/SmartOB.Api/

RUN dotnet restore src/SmartOB.Api/SmartOB.Api.csproj

COPY src/ src/
RUN dotnet publish src/SmartOB.Api/SmartOB.Api.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
RUN adduser --disabled-password --gecos "" appuser
USER appuser

COPY --from=build /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "SmartOB.Api.dll"]
