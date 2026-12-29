-- The one-time code to open the settings page. At most one at a time; only its hash is kept.
create table setup_code (
    only_row   boolean primary key default true check (only_row),
    hash       bytea       not null,
    expires_at timestamptz not null
);
