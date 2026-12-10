-- Per-service PostgreSQL roles and databases with strict cross-service isolation.
-- Each service owns its own database (including its own persist_message outbox/inbox table)
-- and cannot connect to any other service's database.

CREATE ROLE flight_user WITH LOGIN PASSWORD 'flight_pass';
CREATE ROLE flight_service_user WITH LOGIN PASSWORD 'flight_service_pass';
CREATE ROLE identity_user WITH LOGIN PASSWORD 'identity_pass';
CREATE ROLE identity_service_user WITH LOGIN PASSWORD 'identity_service_pass';
CREATE ROLE passenger_user WITH LOGIN PASSWORD 'passenger_pass';
CREATE ROLE passenger_service_user WITH LOGIN PASSWORD 'passenger_service_pass';
CREATE ROLE booking_user WITH LOGIN PASSWORD 'booking_pass';

CREATE DATABASE flight_modular_monolith OWNER flight_user;
CREATE DATABASE flight_service OWNER flight_service_user;
CREATE DATABASE identity_modular_monolith OWNER identity_user;
CREATE DATABASE identity_service OWNER identity_service_user;
CREATE DATABASE passenger_modular_monolith OWNER passenger_user;
CREATE DATABASE passenger_service OWNER passenger_service_user;
CREATE DATABASE booking_persist_message OWNER booking_user;

REVOKE ALL ON DATABASE flight_modular_monolith FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE flight_modular_monolith TO flight_user;

REVOKE ALL ON DATABASE flight_service FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE flight_service TO flight_service_user;

REVOKE ALL ON DATABASE identity_modular_monolith FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE identity_modular_monolith TO identity_user;

REVOKE ALL ON DATABASE identity_service FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE identity_service TO identity_service_user;

REVOKE ALL ON DATABASE passenger_modular_monolith FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE passenger_modular_monolith TO passenger_user;

REVOKE ALL ON DATABASE passenger_service FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE passenger_service TO passenger_service_user;

REVOKE ALL ON DATABASE booking_persist_message FROM PUBLIC;
GRANT ALL PRIVILEGES ON DATABASE booking_persist_message TO booking_user;
