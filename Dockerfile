# Kahve Cards sunucusu: derle → uçtan uca testi çalıştır (geçmezse kurulum durur) → küçük çalışma imajı
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY Assets/_Game/Scripts/Core ./Assets/_Game/Scripts/Core
COPY Server ./Server
RUN dotnet publish Server/KahveCards.Server.csproj -c Release -o /app
RUN cd /app && dotnet KahveCards.Server.dll --selftest

FROM mcr.microsoft.com/dotnet/aspnet:8.0
WORKDIR /app
COPY --from=build /app .
ENV PORT=5080 DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 5080
ENTRYPOINT ["dotnet", "KahveCards.Server.dll"]
