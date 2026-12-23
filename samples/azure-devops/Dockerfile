# syntax=docker/dockerfile:1
# The image workflow.loom.cs builds. Change the project path and the app's name (yours).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0
WORKDIR /src
COPY . .

# The package feed token from Key Vault, as a build secret: it's there for this RUN only and isn't
# kept in the image or its history. A feed that needs no token can drop the mount and the
# workflow's "Read the package feed token" step and Secrets.
RUN --mount=type=secret,id=feed_token,env=FEED_TOKEN \
    dotnet publish src/MyApp/MyApp.csproj -c Release -o /app -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENTRYPOINT ["dotnet", "MyApp.dll"]
