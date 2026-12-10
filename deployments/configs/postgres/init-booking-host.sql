CREATE ROLE booking_host_user WITH LOGIN PASSWORD 'booking_host_pass';
CREATE DATABASE booking_host_outbox OWNER booking_host_user;
REVOKE ALL ON DATABASE booking_host_outbox FROM PUBLIC;
