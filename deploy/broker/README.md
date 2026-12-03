# The workflow broker — local Docker (XD01-551)

The local stack's integration-event broker is Microsoft's
[Azure Service Bus Emulator](https://learn.microsoft.com/azure/service-bus-messaging/overview-emulator). Production uses
Azure Service Bus, so the local hosts run the same transport (`Workflow:Outbox:Transport=ServiceBus`) and the same consumers
as production. Every host publishes to and reads from **one topic**, `geoassets.workflow`, and each consumer reads its
**own subscription**:

| Host | Consumer | Subscription | Message type (correlation filter on the subject) |
|---|---|---|---|
| Shared kernel (`deploy/server`) | target ledger (releases a closed order's targets) | `kernel-ledger` | `geoassets.workflow.order-state-changed.v1` |
| Shared kernel | asset mutation apply (catalog instance `default`) | `kernel-apply` | `geoassets.assets.mutation-batch-requested.v1` |
| NeutralOperator.Server (`deploy/neutral-operator`) | approval saga, applied | `neutral-operator-applied` | `geoassets.assets.mutation-batch-applied.v1` |
| NeutralOperator.Server | approval saga, rejected | `neutral-operator-rejected` | `geoassets.assets.mutation-batch-rejected.v1` |
| Silo `<company>` (`deploy/distributor-silo`) | target ledger | `silo-<company>-ledger` | `geoassets.workflow.order-state-changed.v1` |
| Silo `<company>` | asset mutation apply (catalog instance = its tenant domain) | `silo-<company>-apply` | `geoassets.assets.mutation-batch-requested.v1` |

`Config.json` declares the topic and these subscriptions for `coelba`, `cemar` and `cepisa`. The emulator creates no entity
on a client's request. A new silo, or any other new consumer, therefore needs its subscription added to `Config.json` and
the emulator restarted (`docker compose -f deploy/broker/docker-compose.yaml up -d --force-recreate servicebus-emulator`).

Every apply consumer receives every batch and applies only the ones addressed to its own catalog instance id (it completes
the others). This is why the shared kernel and each silo need subscriptions of their own: two hosts reading one
subscription would take each other's batches.

## Running it

```bash
cp deploy/broker/.env.example deploy/broker/.env    # set MSSQL_SA_PASSWORD (a strong one, see the file)
docker compose -f deploy/broker/docker-compose.yaml up -d
```

`docker compose -f deploy/docker-compose.yaml up --build -d` starts it with the rest of the stack. The kernel and
NeutralOperator.Server then start only once it is healthy.

- **`servicebus-sql`** (container `geoasset-servicebus-sql`): the SQL Server the emulator stores its entities in. It is
  published for `linux/amd64` only, so on Apple Silicon it runs emulated, which makes it slower to start and costs about
  2 GB of the Docker VM's memory.
- **`servicebus-emulator`** (container `geoasset-servicebus`): AMQP on `servicebus-emulator:5672` on `geoassets_default`,
  and `127.0.0.1:5672` / `127.0.0.1:5300` (health) on the host.
- **`servicebus-ready`**: a one-shot job. The emulator image has no shell, so Compose can't run a healthcheck inside it.
  This job polls `GET /health` instead, for up to 5 minutes, and exits 0 once the emulator is healthy.

The connection string, used on the network by every host:

```text
Endpoint=sb://servicebus-emulator;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;
```

`SAS_KEY_VALUE` is the emulator's fixed, documented development key, not a secret. `deploy/server` and
`deploy/neutral-operator` use it by default (`WORKFLOW_SERVICEBUS_CONNECTION_STRING`). A silo reads it from its
git-ignored `<company>.broker.env` (`deploy/distributor-silo/broker.env.example`).

## Checks

```bash
curl -fsS http://127.0.0.1:5300/health                      # 200 once the entities are created
docker logs geoasset-servicebus 2>&1 | grep -m1 "Successfully Up"
```

The emulator logs no client connections. To see that a host is connected, count its established AMQP connections:
`docker exec geoasset-server bash -c "awk '\$3 ~ /:1628\$/ && \$4==\"01\"' /proc/net/tcp /proc/net/tcp6 | wc -l"`
(`1628` is 5672 in hex). A Service Bus saga consumer configured with a topic but no subscription of its own refuses to
start the host (`IntegrationConsumerHostExtensions`).

## Limits of the emulator

- Messages live at most **1 hour**: `DefaultMessageTimeToLive` is `PT1H` and expired messages are not dead-lettered. A
  host that is down for longer loses what was published meanwhile. Its own outbox has already marked those messages
  dispatched, so an approval saga that never got its answer times out (`Saga:ApplyTimeout`). Retry it with
  `POST /api/workflow/service-orders/{id}/occupancy-saga/retry`.
- One namespace and at most 50 entities. Entities and messages are kept in `servicebus-sql`, which has no volume, so a
  recreated container starts empty.
- It is for development only. Production is an Azure Service Bus namespace with the same topic and subscriptions
  (XD01-556).

## Kafka instead

The hosts also support Kafka (`Workflow:Outbox:Transport=Kafka`, the `WorkflowKafka`/`WorkflowKafkaConsumer` sections),
which is lighter locally: `apache/kafka-native`, about 300 MB, no SQL Server. Kafka needs no declared entities, but each
host needs consumer groups of its own (`WorkflowKafkaConsumer__GroupId`; a silo's default is `geoassets-silo-<company>`).
`deploy/distributor-silo/README.md` ("Occupancy write-back from NeutralOperator orders") shows the settings. No Kafka
service is shipped here: the live Kafka suites of XD01-527 use Testcontainers.
