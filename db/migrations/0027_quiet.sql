-- "Ruhig" (Peter, 24.12.2026): only Heute, Ziel, Projekte and Ablage stay visible and nothing sends notifications.
-- Whoever already uses Life starts quiet, anyone new starts with everything.
alter table users add column quiet boolean not null default true;
alter table users alter column quiet set default false;
