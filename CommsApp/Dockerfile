# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Copy project files for restore (layer-cached until csproj changes)
COPY CommsTypes/CommsTypes.csproj CommsTypes/
COPY CommsApp/CommsApp.csproj CommsApp/

RUN dotnet restore CommsApp/CommsApp.csproj

# Copy source and publish
COPY CommsTypes/ CommsTypes/
COPY CommsApp/ CommsApp/

RUN dotnet publish CommsApp/CommsApp.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Run as non-root
RUN addgroup --system --gid 1001 appgroup \
 && adduser  --system --uid 1001 --ingroup appgroup appuser

COPY --from=build /app/publish .

RUN chown -R appuser:appgroup /app
USER appuser

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "CommsApp.dll"]
