#!/bin/bash

# Usage: ./updateUserById.sh <userId> [name] [password]
USER_ID=${1:-"1001"}
NAME=${2:-"Updated User"}
PASSWORD=${3:-"654321"}

PAYLOAD=$(cat <<EOF
{
  "command": "update_user",
  "userId": "$USER_ID",
  "name": "$NAME",
  "password": "$PASSWORD",
  "card": "",
  "privilege": 0,
  "enabled": true
}
EOF
)

docker exec bioface-rabbitmq rabbitmqadmin publish exchange=amq.default routing_key=bioface.commands payload="$PAYLOAD"
