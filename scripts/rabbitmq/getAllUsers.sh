#!/bin/bash

# Usage: ./getAllUsers.sh

PAYLOAD=$(cat <<EOF
{
  "command": "get_user",
  "userId": ""
}
EOF
)

docker exec bioface-rabbitmq rabbitmqadmin publish exchange=amq.default routing_key=bioface.commands payload="$PAYLOAD"
