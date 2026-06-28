#!/bin/bash

# Usage: ./deleteUserById.sh <userId>
USER_ID=${1:-"1001"}

PAYLOAD=$(cat <<EOF
{
  "command": "delete_user",
  "userId": "$USER_ID"
}
EOF
)

docker exec bioface-rabbitmq rabbitmqadmin publish exchange=amq.default routing_key=bioface.commands payload="$PAYLOAD"
