#!/usr/bin/env bash
# Creates an EC2 instance, connects to it over SSH and starts Gander on it.
set -euo pipefail

usage() {
  cat <<'USAGE'
Usage: scripts/launch-ec2.sh [options]

  --domain HOST     Serve Gander at https://HOST. Opens ports 80 and 443 to the internet
                    and adds an Elastic IP. Without it, only SSH is open and you reach
                    Gander through an SSH tunnel.
  --type TYPE       Instance type (default: t4g.small)
  --disk GB         Disk size (default: 20)
  --region REGION   AWS region (default: from your AWS CLI settings)
  --ssh-cidr CIDR   Addresses that may use SSH (default: your current public address)
  --yes             Do not ask before creating anything
  --help            Show this

Needs AWS CLI v2, signed in, and a default VPC in the region.
USAGE
}

die() { echo "Error: $*" >&2; exit 1; }
step() { echo; echo "==> $*"; }

domain="" type=t4g.small disk=20 region="" ssh_cidr="" yes=""
while [ $# -gt 0 ]; do
  case "$1" in
    --yes) yes=1; shift; continue ;;
    --help|-h) usage; exit 0 ;;
    --domain|--type|--disk|--region|--ssh-cidr) [ -n "${2:-}" ] || die "$1 needs a value." ;;
    *) usage >&2; die "Unknown option: $1" ;;
  esac
  case "$1" in
    --domain) domain=$2 ;;
    --type) type=$2 ;;
    --disk) disk=$2 ;;
    --region) region=$2 ;;
    --ssh-cidr) ssh_cidr=$2 ;;
  esac
  shift 2
done

# The domain ends up in a command on the server, so only let host names through.
[[ -z "$domain" || "$domain" =~ ^[A-Za-z0-9]([A-Za-z0-9.-]*[A-Za-z0-9])?\.[A-Za-z]{2,}$ ]] ||
  die "--domain takes a host name, such as gander.example.com."
[[ "$disk" =~ ^[0-9]+$ ]] && [ "$disk" -ge 20 ] || die "--disk must be 20 or more."

for tool in aws ssh ssh-keygen curl; do
  command -v "$tool" >/dev/null || die "$tool is not installed."
done

export AWS_PAGER=""
region=${region:-${AWS_REGION:-${AWS_DEFAULT_REGION:-$(aws configure get region || true)}}}
[ -n "$region" ] || die "Choose a region with --region."
export AWS_REGION=$region
account=$(aws sts get-caller-identity --query Account --output text) || die "The AWS CLI does not work or is not signed in."

if [ -z "$ssh_cidr" ]; then
  my_ip=$(curl -4 -fsS --max-time 10 https://checkip.amazonaws.com) || die "Could not find your public address. Pass --ssh-cidr."
  ssh_cidr=$my_ip/32
fi

vpc=$(aws ec2 describe-vpcs --filters Name=is-default,Values=true --query 'Vpcs[0].VpcId' --output text)
[ "$vpc" != None ] || die "$region has no default VPC. Create one with: aws ec2 create-default-vpc --region $region"

case "$(aws ec2 describe-instance-types --instance-types "$type" \
  --query 'InstanceTypes[0].ProcessorInfo.SupportedArchitectures' --output text)" in
  *arm64*) arch=arm64 ;;
  *x86_64*) arch=amd64 ;;
  *) die "Could not work out the architecture of $type." ;;
esac

name=gander-$(date +%Y%m%d-%H%M%S)
key=$HOME/.ssh/$name

echo "This creates in AWS account $account, region $region:"
echo "  - $type instance with Ubuntu 24.04 and a $disk GB disk, named $name"
echo "  - security group and key pair with the same name, with SSH open to $ssh_cidr"
[ -z "$domain" ] || echo "  - Elastic IP, with ports 80 and 443 open to everyone"
echo "AWS charges for these until you delete them."
if [ -z "$yes" ]; then
  read -r -p "Continue? [y/N] " answer || true
  [[ "${answer:-}" =~ ^[Yy] ]] || die "Nothing was created."
fi

key_pair="" group="" instance="" address="" finished=""

removal_commands() {
  if [ -n "$instance" ]; then
    echo "  aws ec2 terminate-instances --region $region --instance-ids $instance"
    echo "  aws ec2 wait instance-terminated --region $region --instance-ids $instance"
  fi
  [ -z "$address" ] || echo "  aws ec2 release-address --region $region --allocation-id $address"
  [ -z "$group" ] || echo "  aws ec2 delete-security-group --region $region --group-id $group"
  [ -z "$key_pair" ] || echo "  aws ec2 delete-key-pair --region $region --key-name $name"
}

on_exit() {
  if [ -z "$finished" ] && [ -n "$key_pair" ]; then
    {
      echo
      echo "Setup did not finish. What was created is still there. To delete it:"
      removal_commands
      echo "If you interrupted it, something may be missing from this list. Look in the EC2 console,"
      echo "region $region, for instances, security groups and Elastic IPs named $name."
    } >&2
  fi
}
trap on_exit EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

step "Creating the key pair and security group"
mkdir -p "$HOME/.ssh" && chmod 700 "$HOME/.ssh"
ssh-keygen -q -t ed25519 -N "" -C "$name" -f "$key"
key_pair=1
aws ec2 import-key-pair --key-name "$name" --public-key-material "fileb://$key.pub" >/dev/null

group=$(aws ec2 create-security-group --group-name "$name" --description "Gander" --vpc-id "$vpc" \
  --query GroupId --output text)
open_port() {
  aws ec2 authorize-security-group-ingress --group-id "$group" --protocol tcp --port "$1" --cidr "$2" >/dev/null
}
open_port 22 "$ssh_cidr"
if [ -n "$domain" ]; then
  open_port 80 0.0.0.0/0
  open_port 443 0.0.0.0/0
fi

step "Starting the instance"
# The hop limit of 2 lets the container use an IAM role attached to the instance, for Bedrock.
instance=$(aws ec2 run-instances \
  --image-id "resolve:ssm:/aws/service/canonical/ubuntu/server/24.04/stable/current/$arch/hvm/ebs-gp3/ami-id" \
  --instance-type "$type" \
  --key-name "$name" \
  --security-group-ids "$group" \
  --block-device-mappings "DeviceName=/dev/sda1,Ebs={VolumeSize=$disk,VolumeType=gp3,Encrypted=true}" \
  --metadata-options HttpTokens=required,HttpPutResponseHopLimit=2 \
  --tag-specifications \
    "ResourceType=instance,Tags=[{Key=Name,Value=$name}]" \
    "ResourceType=volume,Tags=[{Key=Name,Value=$name}]" \
  --query 'Instances[0].InstanceId' --output text)
echo "$instance"
aws ec2 wait instance-running --instance-ids "$instance"

if [ -n "$domain" ]; then
  address=$(aws ec2 allocate-address --domain vpc \
    --tag-specifications "ResourceType=elastic-ip,Tags=[{Key=Name,Value=$name}]" \
    --query AllocationId --output text)
  aws ec2 associate-address --allocation-id "$address" --instance-id "$instance" >/dev/null
  ip=$(aws ec2 describe-addresses --allocation-ids "$address" --query 'Addresses[0].PublicIp' --output text)
  echo "Add this DNS record now, so the certificate can be issued: $domain  A  $ip"
else
  ip=$(aws ec2 describe-instances --instance-ids "$instance" \
    --query 'Reservations[0].Instances[0].PublicIpAddress' --output text)
  [ "$ip" != None ] || die "The instance has no public address. Check that the default subnets assign one."
fi

step "Waiting for SSH on $ip"
# The alias keeps a reused IP address from clashing with an old known_hosts entry.
ssh_options=(-i "$key" -o IdentitiesOnly=yes -o "HostKeyAlias=$name" -o StrictHostKeyChecking=accept-new
  -o ConnectTimeout=5 -o ServerAliveInterval=30)
tries=0
until ssh "${ssh_options[@]}" -o BatchMode=yes "ubuntu@$ip" true 2>/dev/null; do
  tries=$((tries + 1))
  [ "$tries" -lt 40 ] || die "Could not connect to $ip over SSH."
  sleep 5
done

step "Installing Gander. The build takes a few minutes"
# shellcheck disable=SC2029 # The domain is meant to be filled in here.
ssh "${ssh_options[@]}" "ubuntu@$ip" "sudo bash -s -- '$domain'" <<'REMOTE'
set -euo pipefail

main() {
  local domain=$1
  export DEBIAN_FRONTEND=noninteractive
  cloud-init status --wait >/dev/null || true

  # Building the image needs more memory than running it.
  fallocate -l 2G /swapfile
  chmod 600 /swapfile
  mkswap /swapfile >/dev/null
  swapon /swapfile
  echo "/swapfile none swap sw 0 0" >> /etc/fstab

  # Ubuntu refreshes its package lists soon after the first boot, and the lock timeout does not cover those.
  local tries=0
  until apt-get -qq update; do
    tries=$((tries + 1))
    [ "$tries" -lt 30 ] || { echo "Could not update the package lists." >&2; return 1; }
    sleep 10
  done
  apt-get -o DPkg::Lock::Timeout=300 -qq install -y docker.io docker-buildx docker-compose-v2 git >/dev/null

  git clone --quiet https://github.com/asofianidis/gander.git /opt/gander
  cd /opt/gander

  (umask 077 && echo "GANDER_SETUPTOKEN=$(openssl rand -hex 16)" > .env)

  # Port 8080 is only reachable from the server itself: through the proxy or an SSH tunnel.
  cat > compose.override.yaml <<'YAML'
services:
  gander:
    ports: !override
      - "127.0.0.1:8080:8080"
YAML
  if [ -n "$domain" ]; then
    echo "BEHIND_PROXY=true" >> .env
    cat >> compose.override.yaml <<YAML
  caddy:
    image: caddy:2
    restart: unless-stopped
    command: caddy reverse-proxy --from $domain --to gander:8080
    ports:
      - "80:80"
      - "443:443"
    volumes:
      - caddy-data:/data

volumes:
  caddy-data:
YAML
  fi

  docker compose --progress plain up -d --build
  curl --retry 30 --retry-delay 2 --retry-all-errors -fsS -o /dev/null http://127.0.0.1:8080/healthz
}

# Without this, a command that reads its input would swallow the rest of the script.
main "$@" </dev/null
REMOTE

token=$(ssh "${ssh_options[@]}" "ubuntu@$ip" "sudo sed -n 's/^GANDER_SETUPTOKEN=//p' /opt/gander/.env")
connect="ssh -i $key -o IdentitiesOnly=yes -o HostKeyAlias=$name"

step "Gander is running"
if [ -n "$domain" ]; then
  echo "Open:         https://$domain (once the DNS record points to $ip)"
  echo "If HTTPS does not work a few minutes after that, ask for the certificate again:"
  echo "              $connect ubuntu@$ip 'cd /opt/gander && sudo docker compose restart caddy'"
else
  echo "Open a tunnel: $connect -L 8080:localhost:8080 ubuntu@$ip"
  echo "Then open:     http://localhost:8080"
fi
echo "Setup token:  $token"
echo "Connect:      $connect ubuntu@$ip"
echo "Upgrade:      scripts/upgrade.sh --server ubuntu@$ip --key $key"
echo "Files:        /opt/gander"
echo
echo "To delete everything, including Gander's data:"
removal_commands
finished=1
