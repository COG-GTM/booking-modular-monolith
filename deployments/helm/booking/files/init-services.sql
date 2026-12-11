\getenv identity_password IDENTITY_DB_PASSWORD
\getenv flight_password FLIGHT_DB_PASSWORD
\getenv passenger_password PASSENGER_DB_PASSWORD
\getenv booking_password BOOKING_DB_PASSWORD

CREATE ROLE identity_service_user WITH LOGIN PASSWORD :'identity_password';
CREATE DATABASE identity_service OWNER identity_service_user;
REVOKE ALL ON DATABASE identity_service FROM PUBLIC;

CREATE ROLE flight_service_user WITH LOGIN PASSWORD :'flight_password';
CREATE DATABASE flight_service OWNER flight_service_user;
REVOKE ALL ON DATABASE flight_service FROM PUBLIC;

CREATE ROLE passenger_service_user WITH LOGIN PASSWORD :'passenger_password';
CREATE DATABASE passenger_service OWNER passenger_service_user;
REVOKE ALL ON DATABASE passenger_service FROM PUBLIC;

CREATE ROLE booking_host_user WITH LOGIN PASSWORD :'booking_password';
CREATE DATABASE booking_host_outbox OWNER booking_host_user;
REVOKE ALL ON DATABASE booking_host_outbox FROM PUBLIC;
