# Imagen única: PROJECT=Fcc.Gateway o PROJECT=Fcc.EchoBackend
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG PROJECT
WORKDIR /src
COPY src/${PROJECT}/${PROJECT}.csproj src/${PROJECT}/
RUN dotnet restore src/${PROJECT}/${PROJECT}.csproj
COPY src/${PROJECT}/ src/${PROJECT}/
RUN dotnet publish src/${PROJECT}/${PROJECT}.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG PROJECT
ENV APP_DLL=${PROJECT}.dll
WORKDIR /app
COPY --from=build /app .
EXPOSE 8080
# Sin root: es el usuario "app" que ya trae la imagen de .NET. Va como número para que Kubernetes lo acepte con runAsNonRoot.
USER $APP_UID
ENTRYPOINT ["sh", "-c", "exec dotnet $APP_DLL"]
