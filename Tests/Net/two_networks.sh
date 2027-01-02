#!/usr/bin/env bash
# The protected transport between two networks of this Linux computer, with a router and NAT in between: real TCP of the system, with lost and late packets and with cuts.
#
#     sudo Tests/Net/two_networks.sh <folder with OIDDA.PemTests.dll> <a folder for the results>
#
#     server 203.0.113.2  ---  router (NAT, 2% lost and 40 +- 10 ms of delay each way)  ---  client 192.168.77.2
#
# They are two network stacks, not two computers. It needs root, iproute2, iptables and tcpdump, and changes nothing outside of the namespaces it makes.
set -euo pipefail
bin=$(realpath "$1"); mkdir -p "$2"; out=$(realpath "$2"); dotnet=$(command -v dotnet); tool=("$dotnet" "$bin/OIDDA.PemTests.dll"); bad=0
say() { if [ "$1" = 0 ]; then echo "PASS $2"; else echo "FAIL $2"; bad=1; fi; }
clean() { local pids; pids=$(jobs -p); [ -z "$pids" ] || kill $pids 2>/dev/null || true; for n in srv rtr cli; do ip netns del "oidda-$n" 2>/dev/null || true; done; }
trap clean EXIT

for n in srv rtr cli; do ip netns add "oidda-$n"; ip -n "oidda-$n" link set lo up; done
ip link add os0 netns oidda-srv type veth peer name rs0 netns oidda-rtr
ip link add oc0 netns oidda-cli type veth peer name rc0 netns oidda-rtr
ip -n oidda-srv addr add 203.0.113.2/24 dev os0; ip -n oidda-rtr addr add 203.0.113.1/24 dev rs0
ip -n oidda-cli addr add 192.168.77.2/24 dev oc0; ip -n oidda-rtr addr add 192.168.77.1/24 dev rc0
ip -n oidda-srv link set os0 up; ip -n oidda-cli link set oc0 up; ip -n oidda-rtr link set rs0 up; ip -n oidda-rtr link set rc0 up
ip -n oidda-cli route add default via 192.168.77.1 # the server has no way back to this network: only the NAT leads there
ip netns exec oidda-rtr sysctl -qw net.ipv4.ip_forward=1
ip netns exec oidda-rtr iptables -t nat -A POSTROUTING -o rs0 -j MASQUERADE
for d in rs0 rc0; do ip netns exec oidda-rtr tc qdisc add dev $d root netem delay 40ms 10ms loss 2%; done
ip netns exec oidda-cli ping -c 4 -W 3 203.0.113.2 | tail -2

ip netns exec oidda-rtr tcpdump -i rs0 -s 0 -U -w "$out/traffic.pcap" 'tcp' 2> "$out/tcpdump.txt" & watch=$!
sleep 1
server() { ip netns exec oidda-srv "${tool[@]}" --net-server "$1" --seconds "$2" --pin-file "$out/pin-$1" > "$out/server-$1.txt" 2>&1; }
client() { ip netns exec oidda-cli "${tool[@]}" --net-client 203.0.113.2 "$1" "$(cat "$out/pin-$1")" "${@:2}" > "$out/client-$1.txt" 2>&1; }
cut_at() { sleep "$2"; for p in sport dport; do ip netns exec oidda-rtr iptables -I FORWARD -p tcp --$p "$1" -j DROP; done; sleep "$3"; for p in sport dport; do ip netns exec oidda-rtr iptables -D FORWARD -p tcp --$p "$1" -j DROP; done; }

# 7001: it leaves and returns every 15 seconds, and nothing passes for 4 seconds: TCP goes on by itself. 7002: nothing passes for 40 seconds, more than the silence after which both sides give up.
server 7001 75 & s1=$!; server 7002 105 & s2=$!
for p in 7001 7002; do for _ in $(seq 100); do [ -s "$out/pin-$p" ] && break; sleep 0.2; done; done
client 7001 --seconds 65 --reconnect-every 15 & c1=$!; client 7002 --seconds 95 --reconnect-every 0 --cuts 1 & c2=$!
cut_at 7001 22 4 & cut_at 7002 15 40 &
r=0; wait $c1 || r=$?; say $r "the client that leaves and returns"; r=0; wait $c2 || r=$?; say $r "the client whose network is cut for 40 seconds"
r=0; wait $s1 || r=$?; say $r "its server"; r=0; wait $s2 || r=$?; say $r "the other server"

r=0; grep -q "lost 0," "$out/client-7001.txt" || r=1; say $r "4 seconds without packets do not end a connection"
r=0; grep -q "from 203.0.113.1, protected: True" "$out/server-7001.txt" || r=1; say $r "the server sees the address of the router: the client really came through the NAT"
r=0; grep -q "has gone" "$out/server-7002.txt" || r=1; say $r "the server too noticed the client that was cut off"

# The same tap must find the marker when it is not protected, or not finding it means nothing.
ip netns exec oidda-srv timeout 20 python3 -c "import socket;s=socket.create_server(('0.0.0.0',7009));c,_=s.accept();c.recv(100)" & plain=$!; sleep 1
grep -aq "OIDDA-MARKER" "$out/traffic.pcap" && r=1 || r=0; say $r "the marker that is in every message is not readable in $(stat -c %s "$out/traffic.pcap") bytes of traffic"
ip netns exec oidda-cli python3 -c "import socket;s=socket.create_connection(('203.0.113.2',7009),15);s.sendall(b'ticket.OIDDA-MARKER.0123456789')"; wait $plain || true; sleep 1
r=0; grep -aq "OIDDA-MARKER" "$out/traffic.pcap" || r=1; say $r "... and the same tap does find it when it is sent without protection"
kill $watch 2>/dev/null || true

for f in client-7001 client-7002 server-7001 server-7002; do echo "== $f"; cat "$out/$f.txt"; done
ip netns exec oidda-rtr tc -s qdisc show | grep -E "netem|Sent"
exit $bad
