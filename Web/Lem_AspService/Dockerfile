#Depending on the operating system of the host machines(s) that will build or run the containers, the image specified in the FROM statement may need to be changed.
#For more information, please see https://aka.ms/containercompat

FROM mcr.microsoft.com/dotnet/aspnet:10.0-nanoserver-ltsc2022 AS base
WORKDIR /app
# Since .NET 8, the default port of the ASP.NET Core images is 8080 (ASPNETCORE_HTTP_PORTS)
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0-nanoserver-ltsc2022 AS build
WORKDIR /src
COPY ["Lem_AspService.csproj", ""]
RUN dotnet restore "./Lem_AspService.csproj"
COPY . .
WORKDIR "/src/."
RUN dotnet build "Lem_AspService.csproj" -c Release -o /app/build

FROM build AS publish
RUN dotnet publish "Lem_AspService.csproj" -c Release -o /app/publish

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENTRYPOINT ["dotnet", "Lem_AspService.dll"]