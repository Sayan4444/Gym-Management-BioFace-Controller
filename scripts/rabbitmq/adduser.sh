#!/bin/bash

# Usage: ./adduser.sh [userId] [name] [password]
USER_ID=${1:-"1001"}
NAME=${2:-"Test User"}
PASSWORD=${3:-"123456"}

PAYLOAD=$(cat <<EOF
{
  "command": "create_user",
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
