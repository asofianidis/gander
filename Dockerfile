FROM --platform=$BUILDPLATFORM node:24-alpine AS web
WORKDIR /web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY Directory.Build.props global.json ./
COPY src/Gander.Api/Gander.Api.csproj src/Gander.Api/
RUN dotnet restore src/Gander.Api
COPY src/ src/
RUN dotnet publish src/Gander.Api -c Release --no-restore -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=api /out ./
COPY --from=web /web/dist ./wwwroot
# The app runs as the image's unprivileged user, so it has to own the volume.
RUN mkdir /data && chown app:app /data
USER app
ENV GANDER_DATADIR=/data ASPNETCORE_HTTP_PORTS=8080
VOLUME /data
EXPOSE 8080
HEALTHCHECK --interval=1m --timeout=10s --start-period=1m CMD ["dotnet", "Gander.Api.dll", "healthcheck"]
ENTRYPOINT ["dotnet", "Gander.Api.dll"]
