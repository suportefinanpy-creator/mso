FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY api/Mso.Api/Mso.Api.csproj api/Mso.Api/
RUN dotnet restore api/Mso.Api/Mso.Api.csproj

COPY api/Mso.Api/ api/Mso.Api/
RUN dotnet publish api/Mso.Api/Mso.Api.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=10000
EXPOSE 10000

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "Mso.Api.dll"]
