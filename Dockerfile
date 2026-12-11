# Panel image: builds the React UI and the ASP.NET Core panel into one container.
FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
COPY --from=web /src/src/OpenHost.Panel/wwwroot ./src/OpenHost.Panel/wwwroot
RUN dotnet publish src/OpenHost.Panel -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV Panel__DataDir=/var/lib/openhost
VOLUME /var/lib/openhost
EXPOSE 8443
ENTRYPOINT ["dotnet", "OpenHost.Panel.dll"]
