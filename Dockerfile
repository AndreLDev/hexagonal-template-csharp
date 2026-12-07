# syntax=docker/dockerfile:1
# API: imagem de produção, para linux/amd64 e linux/arm64.
# Build a partir da raiz do repositório:  docker build -t template-api .
#
# Compilação CRUZADA: o SDK roda na arquitetura da máquina que compila ($BUILDPLATFORM) e
# publica para a arquitetura pedida ($TARGETARCH). Assim o CI (x86) monta a imagem ARM
# (ex.: VMs Ampere) sem emular ARM.

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
# Só os arquivos de projeto primeiro: o restore fica em cache enquanto as dependências não mudam.
COPY global.json Directory.Build.props Directory.Packages.props Template.slnx ./
COPY src/ src/
# "locked": as duas arquiteturas compilam ao mesmo tempo e dividem o mesmo cache do NuGet.
RUN --mount=type=cache,target=/root/.nuget/packages,sharing=locked \
    dotnet publish src/Template.Api/Template.Api.csproj -c Release -a "$TARGETARCH" --self-contained false -o /app \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# Usuário sem privilégios (já vem na imagem: "app", uid 1654); curl só para o HEALTHCHECK.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=build /app .
USER app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=true \
    DOTNET_CLI_TELEMETRY_OPTOUT=true
EXPOSE 8080
HEALTHCHECK --interval=15s --timeout=3s --start-period=20s --retries=5 \
    CMD curl -fsS http://127.0.0.1:8080/health || exit 1
ENTRYPOINT ["dotnet", "Template.Api.dll"]
