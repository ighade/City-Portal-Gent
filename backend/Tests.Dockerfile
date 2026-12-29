# Draait de backendtests bij het opstarten en meldt fouten en overgeslagen tests op Telegram.
FROM mcr.microsoft.com/dotnet/sdk:10.0
WORKDIR /src
COPY ParkingGent.Api/ParkingGent.Api.csproj ParkingGent.Api/
COPY ParkingGent.Api.Tests/ParkingGent.Api.Tests.csproj ParkingGent.Api.Tests/
RUN dotnet restore ParkingGent.Api.Tests/ParkingGent.Api.Tests.csproj
COPY . .
RUN sed -i 's/\r$//' startup-tests.sh
# Bouwen gebeurt pas bij het draaien, zodat ook een bouwfout als melding aankomt.
CMD ["bash", "startup-tests.sh"]
