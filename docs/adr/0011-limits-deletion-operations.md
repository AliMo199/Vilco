# 0011: Limits, deletion and operation

Status: accepted

## Limits

Usage is recorded for each organization without names or content, so it can outlive the project. Before a project, an
analysis or a generation starts, the API touches the row of the organization and then counts. Two starts at the same
moment conflict on that row, so they cannot share the last free place. Uploads only check the total. Parallel uploads can
exceed the storage limit by their own size, which is better than letting them fail.

There are no plans or prices, because nobody has decided on any.

## Deletion

Deleting marks the project and hides it from every query. A job then removes the files below the project's prefix, and
after that the rows. It can be repeated at any point, and an hourly task restarts it if it gave up. A test looks in every
table with a project, so a table that someone adds later cannot be forgotten.

The trigger that protects approved Blueprints now lets them go, but only with a project that was deleted.

Rows of projects, organizations and people stay empty instead of disappearing. Audit entries and other people's work
refer to them.

**Approved Blueprints keep text from a deleted design.** Changing them would break the promise that they are fixed. The
app says so before a design is deleted, and deleting the project removes everything.

## Mail

Any SMTP provider works, with encryption required outside development. Messages wait in memory: the answer then takes
equally long whether an account exists or not, and a mail server that is down breaks nothing. A restart loses waiting
messages, and people can ask for a new one.

## Deployment

One Compose file runs Vilco behind Caddy, which gets certificates by itself. The API image has no shell and no root user.
The design processor and the generation engine sit in a network without a way out. The address of a visitor is taken from
the proxy only, so nobody can invent one to get around a limit.

SQL Server, storage and RabbitMQ are not part of it, because running them safely is work of its own.
