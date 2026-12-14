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
  On every start it first removes the emulator's own database files (`Sb*.mdf`/`Sb*.ldf`), which the emulator recreates
  anyway, and it is given 60 s to stop cleanly (see *Emulator restart-loops with error 5170* below).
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

### Emulator restart-loops with error 5170

On every start the emulator drops and recreates its databases, `SbGatewayDatabase` and `SbMessageContainerDatabase00001`.
If SQL Server is stopped while it creates one, that database's files stay on disk, unknown to SQL Server. Every emulator
start then fails, and `docker logs geoasset-servicebus` shows `Cannot create file
'/var/opt/mssql/data/SbMessageContainerDatabase00001.mdf' because it already exists` (Error Number 5170) (XD01-676).
`servicebus-sql` removes those files whenever it starts, so restart it. The emulator, restarting on its own, then comes up:

```bash
docker compose -f deploy/broker/docker-compose.yaml restart servicebus-sql
```

After any restart of `servicebus-sql`, the emulator's first attempt logs `Unable to open the physical file
".../SbGatewayDatabase.mdf"` (Error Number 5120), because that database's files were just removed. It retries by itself and
is up about 30 s after the restart.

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

### Kafka dead-letter topic

A message whose handler keeps throwing is redelivered from its offset and, after `WorkflowKafkaConsumer__MaxDeliveryAttempts`
(5), published to the **dead-letter topic** — `<topic>.dlq`, i.e. `geoassets.workflow.dlq`, unless
`WorkflowKafkaConsumer__DeadLetterTopicName` names another — with its key, payload and headers plus `dlq-*` headers
(`dlq-original-topic`, `-partition`, `-offset`, `dlq-consumer-group`, `dlq-consumer-name`, `dlq-attempts`,
`dlq-exception-type`, `-message`, `dlq-failed-at`), and only then committed (XD01-541). **No host creates a topic**, this
one included. While it is missing, each dead-letter publish waits up to 30 s for the broker and fails, the message stays
uncommitted and is retried, and every later message of its partition waits behind it: one poison message stalls its
partition for good. (A broker with `auto.create.topics.enable` would create it on the first publish with its own defaults
instead — don't rely on that.)

Create it **with the topic**, with the same partition count and the same retention, so it can take whatever the topic
carries and a dead letter lives at least as long as the messages it came from. One
dead-letter topic serves every consumer of the topic — the kernel, each silo (their own groups on the same
`geoassets.workflow`, XD01-521), NeutralOperator.Server — and `dlq-consumer-group` says whose it is. A host given a topic of
its own (`WorkflowKafkaConsumer__TopicName`) needs that topic's `.dlq` as well.

```bash
# Read the topic's partitions and retention first, then create the dead-letter topic alike. Redpanda:
rpk topic describe geoassets.workflow -X brokers=<bootstrap>                 # PARTITIONS, and retention.ms under CONFIGS
rpk topic create geoassets.workflow.dlq --partitions <n> -c retention.ms=<ms> -X brokers=<bootstrap>
# Apache Kafka:
kafka-topics.sh --bootstrap-server <bootstrap> --describe --topic geoassets.workflow
kafka-configs.sh --bootstrap-server <bootstrap> --describe --entity-type topics --entity-name geoassets.workflow
kafka-topics.sh --bootstrap-server <bootstrap> --create --topic geoassets.workflow.dlq --partitions <n> \
  --replication-factor <the topic's> --config retention.ms=<ms>
```

- **A managed broker** (Confluent Cloud, Amazon MSK, Aiven, Azure Event Hubs' Kafka endpoint, …): declare the dead-letter
  topic wherever its topics are declared (console, CLI, Terraform), next to `geoassets.workflow`, with the same partitions
  and retention. With ACLs, every consuming host's principal also needs **Write** (and Describe) on it — the dead-letter
  producer uses the consumer's own connection settings (`WorkflowKafkaConsumer__BootstrapServers`, `__AdditionalConfig`).
- **Where it is provisioned here**: only the isolated test stack (`deploy/docker-compose.test.yaml`) runs a Kafka broker
  (Redpanda); its `topics` job creates `geoassets.workflow` and `geoassets.workflow.dlq`, 3 partitions each, and the smoke
  suite checks both. `deploy/server`, `deploy/neutral-operator` and `deploy/distributor-silo` use this directory's Service
  Bus Emulator by default; switched to Kafka they use your broker, where you create both topics as above. The Helm charts'
  `broker.transport: Kafka` creates no topic either. Azure (`deploy/terraform/azure`) is Service Bus: a message that keeps
  failing goes to its subscription's own dead-letter queue, which that Terraform already alerts on — nothing to provision.
- **Alerts** ([`deploy/otel/alerts/kafka-dead-letter-alerts.yaml`](../otel/alerts/kafka-dead-letter-alerts.yaml), counter
  `geoassets.messaging.kafka.dead_letters`): `GeoAssetsKafkaMessageDeadLettered` (warning) on any dead letter published,
  `GeoAssetsKafkaDeadLetterPublishFailed` (critical) on any failed dead-letter publish — a stalled partition, usually this
  topic missing or not writable.
- **Reading and replaying a dead letter**: `rpk topic consume geoassets.workflow.dlq -n 1 -o <offset>` prints it with its
  headers. A dead-lettered message was never recorded in the consumer's inbox, so once its cause is fixed, producing it
  again on `geoassets.workflow` with its key, payload and original headers (without the `dlq-*` ones) has it handled once.
