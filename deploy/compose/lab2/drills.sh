#!/usr/bin/env bash
# Automated failure drills for Lab 2 (docker compose).
# Each drill uses a fresh random word (synthetic data), injects one failure, observes the system
# through RabbitMQ / MongoDB (not through application logs) and checks the final answer itself.
#
#   deploy/compose/lab2/drills.sh                 # all drills
#   deploy/compose/lab2/drills.sh worker_killed   # selected drills
#
# Exit code = number of failed drills.
set -uo pipefail

COMPOSE_FILE=${COMPOSE_FILE:-deploy/compose/lab2/docker-compose.yml}
API=${API:-http://localhost:8080}
RMQ_API=${RMQ_API:-http://localhost:15672/api}
RMQ_AUTH=${RMQ_AUTH:-crackhash:${RABBIT_PASSWORD:-crackhash-local-only}}
LONG_LEN=${LONG_LEN:-6}       # word length for requests that must outlive the injected failure
SHORT_LEN=${SHORT_LEN:-4}
WAIT_READY=${WAIT_READY:-420} # seconds

C() { docker compose -f "$COMPOSE_FILE" "$@"; }
log() { printf '[%s] %s\n' "$(date +%H:%M:%S)" "$*"; }
md5() { printf '%s' "$1" | md5sum | cut -d' ' -f1; }
random_word() { LC_ALL=C tr -dc 'a-z0-9' </dev/urandom | head -c "$1"; }

# submit <word> <maxLength> -> prints requestId; retries while the API answers 503 (e.g. during failover)
submit() {
  local body id code
  for _ in $(seq 1 60); do
    body=$(curl -s -o /tmp/crackhash_submit -w '%{http_code}' -X POST "$API/api/hash/crack" \
      -H 'Content-Type: application/json' -d "{\"hash\":\"$(md5 "$1")\",\"maxLength\":$2}")
    code=$body
    if [[ $code == 200 ]]; then
      id=$(jq -r .requestId </tmp/crackhash_submit)
      echo "$id"
      return 0
    fi
    sleep 1
  done
  return 1
}

status() { curl -s "$API/api/hash/status?requestId=$1"; }

# wait_ready <requestId> <word> -> 0 if READY and the word is in data
wait_ready() {
  local s deadline=$((SECONDS + WAIT_READY))
  while ((SECONDS < deadline)); do
    s=$(status "$1" 2>/dev/null || true)
    case $(jq -r '.status // empty' <<<"$s" 2>/dev/null) in
      READY)
        if jq -e --arg w "$2" '.data | index($w)' <<<"$s" >/dev/null; then
          log "request $1 READY with expected word"
          return 0
        fi
        log "request $1 READY but expected word is missing: $s"
        return 1 ;;
      ERROR)
        log "request $1 ended in ERROR: $s"
        return 1 ;;
    esac
    sleep 2
  done
  log "request $1 not READY after ${WAIT_READY}s (last: $s)"
  return 1
}

queue() { curl -s -u "$RMQ_AUTH" "$RMQ_API/queues/%2F/$1"; }
# Counts come from rabbitmqctl (authoritative). The management API serves sampled statistics that are
# empty for a few seconds after a broker restart, which would look like message loss.
q_count() {
  local n
  n=$(C exec -T rabbitmq rabbitmqctl list_queues -q name "$2" 2>/dev/null | awk -v q="$1" '$1 == q { print $2 }')
  echo "${n:-0}"
}
q_ready() { q_count "$1" messages_ready; }
q_unacked() { q_count "$1" messages_unacknowledged; }
q_redelivered() { queue "$1" | jq '.message_stats.redeliver // 0' 2>/dev/null || echo 0; }

# Predicates are functions so that wait_until re-evaluates them on every iteration.
ready_at_least() { (($(q_ready "$1") >= $2)); }
unacked_at_least() { (($(q_unacked "$1") >= $2)); }
redelivered_more_than() { (($(q_redelivered crackhash.tasks) > $1)); }
queues_idle() { (($(q_ready crackhash.tasks) + $(q_unacked crackhash.tasks) + $(q_ready crackhash.results) + $(q_unacked crackhash.results) == 0)); }
broker_up() { curl -sf -u "$RMQ_AUTH" "$RMQ_API/queues/%2F/crackhash.tasks" >/dev/null; }
primary_is_not() { local p; p=$(mongo_primary) && [[ $p != "$1" ]]; }

# wait_until <seconds> <command...>
wait_until() {
  local deadline=$((SECONDS + $1)); shift
  until "$@"; do
    ((SECONDS >= deadline)) && return 1
    sleep 1
  done
}

mongo_primary() {
  local node p
  for node in mongo1 mongo2 mongo3; do
    p=$(C exec -T "$node" mongosh --quiet --eval 'db.hello().primary' 2>/dev/null | tr -d '\r') || continue
    [[ -n $p && $p != undefined ]] && { echo "${p%%:*}"; return 0; }
  done
  return 1
}

api_up() { curl -sf "$API/health/live" >/dev/null; }

# ---------------------------------------------------------------- drills

drill_manager_down() {
  local word id
  word=$(random_word "$LONG_LEN"); id=$(submit "$word" "$LONG_LEN") || return 1
  log "submitted $id, waiting until workers are busy"
  wait_until 30 unacked_at_least crackhash.tasks 1 || { log "tasks never reached workers"; return 1; }
  C stop manager >/dev/null 2>&1; log "manager STOPPED"
  wait_until 300 ready_at_least crackhash.results 1 || { log "no results accumulated while manager was down"; C start manager >/dev/null 2>&1; return 1; }
  log "evidence: $(q_ready crackhash.results) result(s) waiting in crackhash.results while the manager is down"
  C start manager >/dev/null 2>&1; log "manager STARTED"
  wait_until 60 api_up || return 1
  wait_ready "$id" "$word"
}

drill_mongo_primary_down() {
  local word id old new short sid
  word=$(random_word "$LONG_LEN"); id=$(submit "$word" "$LONG_LEN") || return 1
  wait_until 30 unacked_at_least crackhash.tasks 1 || return 1
  old=$(mongo_primary) || { log "cannot find primary"; return 1; }
  C stop "$old" >/dev/null 2>&1; log "primary $old STOPPED"
  wait_until 60 primary_is_not "$old" || { log "no new primary elected"; C start "$old" >/dev/null 2>&1; return 1; }
  new=$(mongo_primary); log "evidence: new primary is $new (was $old)"
  short=$(random_word "$SHORT_LEN"); sid=$(submit "$short" "$SHORT_LEN") || { log "new request not accepted after failover"; C start "$old" >/dev/null 2>&1; return 1; }
  log "new request $sid accepted after failover"
  local rc=0
  wait_ready "$sid" "$short" || rc=1
  wait_ready "$id" "$word" || rc=1
  C start "$old" >/dev/null 2>&1; log "old primary $old STARTED (rejoins as secondary)"
  return $rc
}

drill_rabbit_restart() {
  local word id
  C stop worker >/dev/null 2>&1; log "all workers STOPPED (tasks must wait in the queue)"
  word=$(random_word 5); id=$(submit "$word" 5) || return 1
  wait_until 30 ready_at_least crackhash.tasks 1 || { log "tasks did not reach the queue"; C start worker >/dev/null 2>&1; return 1; }
  sleep 6 # management stats are refreshed every 5s: let all parts show up
  local before; before=$(q_ready crackhash.tasks)
  C restart rabbitmq >/dev/null 2>&1; log "rabbitmq RESTARTED with $before task(s) queued"
  wait_until 90 broker_up || return 1
  local after; after=$(q_ready crackhash.tasks)
  log "evidence: tasks in queue before restart $before, after restart $after"
  C start worker >/dev/null 2>&1; log "workers STARTED"
  [[ $after -ge $before ]] || { log "messages were lost by the restart"; return 1; }
  wait_ready "$id" "$word"
}

drill_broker_down_on_submit() {
  local word id
  C stop rabbitmq >/dev/null 2>&1; log "rabbitmq STOPPED"
  word=$(random_word "$SHORT_LEN"); id=$(submit "$word" "$SHORT_LEN") || { log "request not accepted while broker is down"; C start rabbitmq >/dev/null 2>&1; return 1; }
  log "evidence: request $id accepted while the broker is down ($(status "$id"))"
  sleep 5
  C start rabbitmq >/dev/null 2>&1; log "rabbitmq STARTED"
  wait_ready "$id" "$word"
}

drill_worker_killed() {
  local word id victim redeliver_before redeliver_after
  word=$(random_word "$LONG_LEN"); id=$(submit "$word" "$LONG_LEN") || return 1
  if ! wait_until 30 unacked_at_least crackhash.tasks 1; then
    # With autoAck nothing is ever "unacknowledged": proceed anyway, the drill must expose the loss.
    log "warning: no unacknowledged deliveries observed — tasks may be auto-acknowledged"
    sleep 5
  fi
  redeliver_before=$(q_redelivered crackhash.tasks)
  victim=$(C ps -q worker | head -n1)
  docker kill "$victim" >/dev/null; log "worker ${victim:0:12} KILLED (SIGKILL) while processing a task"
  wait_until 30 redelivered_more_than "$redeliver_before" \
    && log "evidence: broker redelivered the unacknowledged task" \
    || log "no redelivery observed yet"
  local rc=0
  wait_ready "$id" "$word" || rc=1
  docker start "$victim" >/dev/null; log "killed worker STARTED again"
  return $rc
}

# ---------------------------------------------------------------- runner

ALL=(manager_down mongo_primary_down rabbit_restart broker_down_on_submit worker_killed)
SELECTED=("${@:-${ALL[@]}}")
declare -A RESULT
FAILED=0

wait_until 60 api_up || { log "API $API is not reachable"; exit 100; }
for name in "${SELECTED[@]}"; do
  log "=== drill: $name"
  # Leftovers of a previous drill would delay this one: start only on idle queues.
  wait_until 600 queues_idle || log "queues are still busy, starting anyway"
  if "drill_$name"; then RESULT[$name]=PASS; else RESULT[$name]=FAIL; FAILED=$((FAILED + 1)); fi
  log "=== $name: ${RESULT[$name]}"
done

echo
printf '%-26s %s\n' DRILL RESULT
for name in "${SELECTED[@]}"; do printf '%-26s %s\n' "$name" "${RESULT[$name]}"; done
exit "$FAILED"
