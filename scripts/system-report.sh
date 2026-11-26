#!/usr/bin/env bash
# ==============================================================================
# SysMonitor - Windows Git Bash System Report Utility (CSE324 OS Project)
# Demonstrates: variables, user input, functions, if/else, for/while loops,
#               case statements, command substitution, pipes/redirection, exit codes
# Targets Windows Git Bash (MSYS2) without requiring WSL, free, or wmic.
# ==============================================================================

set -u

REPORT_MODE="full"
WARN_THRESHOLD=90
OUT_FORMAT="txt"
OUT_FILE=""
INTERACTIVE=0
WARNING_COUNT=0
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEFAULT_REPORT_DIR="${LOCALAPPDATA:-$HOME}/SysMonitor/reports"
DEFAULT_REPORT_DIR="${DEFAULT_REPORT_DIR//\\//}"

show_help() {
    cat << 'EOF'
Usage: system-report.sh [OPTIONS]

Options:
  --sys            Generate System Information section only
  --cpu-mem        Generate CPU and Memory section only
  --disk           Generate Disk Usage and Warnings section only
  --full           Generate Full Report (default)
  --warn <pct>     Disk warning threshold percentage (10-99, default: 90)
  --format <ext>   Output format: txt or csv (default: txt)
  --out <path>     Save report to specified file path
  -h, --help       Show this help message

Run with no arguments to launch interactive terminal menu mode.
EOF
}

collect_system_info() {
    local host_name kernel_info os_caption uptime_str raw_secs total_secs hours mins

    host_name="$(hostname 2>/dev/null || echo "${COMPUTERNAME:-WINDOWS-HOST}")"
    kernel_info="$(uname -s 2>/dev/null || echo "MINGW64")"

    # Read Windows OS edition via PowerShell CIM (wmic is deprecated on Windows 11)
    if command -v powershell.exe >/dev/null 2>&1; then
        os_caption="$(powershell.exe -NoProfile -NonInteractive -Command "(Get-CimInstance Win32_OperatingSystem).Caption" </dev/null 2>/dev/null | tr -d '\r')"
        if [ $? -ne 0 ] || [ -z "$os_caption" ]; then
            os_caption="Windows ($kernel_info)"
        else
            os_caption="$os_caption (MINGW64)"
        fi
    else
        os_caption="Windows ($kernel_info)"
    fi

    if [ -r /proc/uptime ]; then
        raw_secs="$(awk '{print int($1)}' /proc/uptime)"
        total_secs="${raw_secs:-0}"
        hours=$(( total_secs / 3600 ))
        mins=$(( (total_secs % 3600) / 60 ))
        uptime_str="${hours} h ${mins} min"
    else
        uptime_str="Unavailable"
    fi

    printf "Generated : %s\n" "$(date '+%Y-%m-%d %H:%M:%S')"
    printf "Host      : %s\n" "$host_name"
    printf "OS        : %s\n" "$os_caption"
    printf "Uptime    : %s\n" "$uptime_str"
}

collect_cpu_memory() {
    local cores cpu_usage mem_total_kb mem_avail_kb mem_total_mb mem_avail_mb mem_used_mb mem_pct

    cores="$(nproc 2>/dev/null || echo "${NUMBER_OF_PROCESSORS:-1}")"

    if command -v powershell.exe >/dev/null 2>&1; then
        cpu_usage="$(powershell.exe -NoProfile -NonInteractive -Command "[math]::Round((Get-CimInstance Win32_Processor | Measure-Object -Property LoadPercentage -Average).Average, 0)" </dev/null 2>/dev/null | tr -d '\r')"
        if [ $? -ne 0 ] || [ -z "$cpu_usage" ]; then
            cpu_usage="0"
        fi
    else
        cpu_usage="0"
    fi

    if [ -r /proc/meminfo ]; then
        mem_total_kb="$(grep -E '^MemTotal:' /proc/meminfo | awk '{print $2}')"
        mem_avail_kb="$(grep -E '^MemAvailable:' /proc/meminfo | awk '{print $2}')"
        if [ -z "$mem_avail_kb" ]; then
            mem_avail_kb="$(grep -E '^MemFree:' /proc/meminfo | awk '{print $2}')"
        fi
        mem_total_mb=$(( ${mem_total_kb:-0} / 1024 ))
        mem_avail_mb=$(( ${mem_avail_kb:-0} / 1024 ))
        mem_used_mb=$(( mem_total_mb - mem_avail_mb ))
        if [ "$mem_total_mb" -gt 0 ]; then
            mem_pct=$(( mem_used_mb * 100 / mem_total_mb ))
        else
            mem_pct=0
        fi
    else
        mem_total_mb=0
        mem_used_mb=0
        mem_avail_mb=0
        mem_pct=0
    fi

    printf "\n--- CPU ---\n"
    printf "Cores     : %s\n" "$cores"
    printf "Usage     : %s%%\n" "$cpu_usage"
    printf "\n--- MEMORY ---\n"
    printf "Total     : %s MB\n" "$mem_total_mb"
    printf "Used      : %s MB (%s%%)\n" "$mem_used_mb" "$mem_pct"
    printf "Free      : %s MB\n" "$mem_avail_mb"
}

collect_disk_usage() {
    local line drive total_gb used_gb pct status_tag
    local disk_lines=()

    printf "\n--- DISK ---\n"

    # Prefer PowerShell CIM for clean local Windows drive letters; fallback to df -BG
    if command -v powershell.exe >/dev/null 2>&1; then
        while IFS= read -r line; do
            line="$(printf '%s' "$line" | tr -d '\r')"
            [ -n "$line" ] && disk_lines+=("$line")
        done < <(powershell.exe -NoProfile -NonInteractive -Command "Get-CimInstance Win32_LogicalDisk -Filter 'DriveType=3' | ForEach-Object { \$t=[math]::Round(\$_.Size/1GB,0); \$u=[math]::Round((\$_.Size-\$_.FreeSpace)/1GB,0); \$p=if(\$_.Size -gt 0){[math]::Round(((\$_.Size-\$_.FreeSpace)/\$_.Size)*100,0)}else{0}; \"\$(\$_.DeviceID)|\$t|\$u|\$p\" }" </dev/null 2>/dev/null)
    fi

    if [ ${#disk_lines[@]} -eq 0 ]; then
        while IFS= read -r line; do
            disk_lines+=("$line")
        done < <(df -BG -P 2>/dev/null | awk 'NR>1 && $1 ~ /^[A-Za-z]:/ {gsub("G","",$2); gsub("G","",$3); gsub("%","",$5); printf "%s|%s|%s|%s\n", substr($1,1,2), $2, $3, $5}')
    fi

    for line in "${disk_lines[@]}"; do
        IFS='|' read -r drive total_gb used_gb pct <<< "$line"
        pct="${pct:-0}"

        if [ "$pct" -ge "$WARN_THRESHOLD" ]; then
            status_tag="[WARN] above ${WARN_THRESHOLD}% threshold"
            WARNING_COUNT=$(( WARNING_COUNT + 1 ))
        else
            status_tag="[ OK ]"
        fi

        printf "  %-4s %6s GB   %6s GB   %3s%%   %s\n" "$drive" "$total_gb" "$used_gb" "$pct" "$status_tag"
    done
}

build_text_report() {
    local sections=()

    case "$REPORT_MODE" in
        sys)
            sections=("sys")
            ;;
        cpu-mem)
            sections=("cpu-mem")
            ;;
        disk)
            sections=("disk")
            ;;
        full)
            sections=("sys" "cpu-mem" "disk")
            ;;
        *)
            echo "Unknown report mode: $REPORT_MODE" >&2
            return 2
            ;;
    esac

    printf "=== SYSMONITOR SYSTEM REPORT ===\n"
    for sec in "${sections[@]}"; do
        case "$sec" in
            sys) collect_system_info ;;
            cpu-mem) collect_cpu_memory ;;
            disk) collect_disk_usage ;;
        esac
    done
}

build_csv_report() {
    local text_output
    text_output="$(build_text_report)"
    printf "Section,Metric,Value\n"
    printf "%s\n" "$text_output" | awk -F':' '
        /^--- / { gsub(/---/, "", $0); gsub(/^[ \t]+|[ \t]+$/, "", $0); sec=$0; next }
        /^===/ { sec="Header"; next }
        /:/ && NF >= 2 {
            k=$1; sub(/^[ \t]+|[ \t]+$/, "", k);
            v=substr($0, index($0, ":")+1); sub(/^[ \t]+|[ \t]+$/, "", v);
            gsub(/"/, "\"\"", k); gsub(/"/, "\"\"", v);
            printf "\"%s\",\"%s\",\"%s\"\n", (sec==""?"System":sec), k, v;
            next
        }
        /\[ OK \]|\[WARN\]/ {
            line=$0; gsub(/^[ \t]+|[ \t]+$/, "", line); gsub(/"/, "\"\"", line);
            printf "\"DISK\",\"Drive\",\"%s\"\n", line
        }'
}

run_and_save_report() {
    local target_dir target_file report_content

    if [ -z "$OUT_FILE" ]; then
        target_dir="$DEFAULT_REPORT_DIR"
        if [ ! -d "$target_dir" ]; then
            mkdir -p "$target_dir"
            if [ $? -ne 0 ]; then
                echo "Error: Failed to create report directory: $target_dir" >&2
                return 1
            fi
        fi
        target_file="$target_dir/system-report_$(date '+%Y-%m-%d_%H%M%S').$OUT_FORMAT"
    else
        target_file="$OUT_FILE"
        target_dir="$(dirname "$target_file")"
        if [ ! -d "$target_dir" ]; then
            mkdir -p "$target_dir" || return 1
        fi
    fi

    WARNING_COUNT=0
    if [ "$OUT_FORMAT" = "csv" ]; then
        report_content="$(build_csv_report)"
    else
        report_content="$(build_text_report)"
    fi

    if [ $? -ne 0 ]; then
        return 2
    fi

    printf "%s\n" "$report_content" | tee "$target_file"
    printf "\nSaved to %s\n" "$target_file"
    return 0
}

show_menu() {
    local choice custom_warn

    while true; do
        printf "\n=== SysMonitor Bash Report Utility ===\n"
        printf "  [1] System information\n"
        printf "  [2] CPU and memory\n"
        printf "  [3] Disk usage and warnings (threshold >= %s%%)\n" "$WARN_THRESHOLD"
        printf "  [4] Full report\n"
        printf "  [5] Set disk warning threshold\n"
        printf "  [0] Exit\n"
        read -r -p "Select an option [0-5]: " choice || break
        choice="${choice//$'\r'/}"
        choice="${choice#$'\xef\xbb\xbf'}"

        case "$choice" in
            1)
                REPORT_MODE="sys"
                run_and_save_report
                ;;
            2)
                REPORT_MODE="cpu-mem"
                run_and_save_report
                ;;
            3)
                REPORT_MODE="disk"
                run_and_save_report
                ;;
            4)
                REPORT_MODE="full"
                run_and_save_report
                ;;
            5)
                read -r -p "Enter disk warning threshold (10-99): " custom_warn || break
                custom_warn="${custom_warn//$'\r'/}"
                if [[ "$custom_warn" =~ ^[0-9]+$ ]] && [ "$custom_warn" -ge 10 ] && [ "$custom_warn" -le 99 ]; then
                    WARN_THRESHOLD="$custom_warn"
                    echo "Threshold updated to ${WARN_THRESHOLD}%."
                else
                    echo "Invalid percentage. Keeping ${WARN_THRESHOLD}%."
                fi
                ;;
            0)
                echo "Exiting system-report.sh."
                exit 0
                ;;
            *)
                echo "Invalid choice. Please enter 0-5."
                ;;
        esac
    done
}

main() {
    if [ $# -eq 0 ]; then
        INTERACTIVE=1
    fi

    while [ $# -gt 0 ]; do
        case "$1" in
            --sys)
                REPORT_MODE="sys"
                shift
                ;;
            --cpu-mem)
                REPORT_MODE="cpu-mem"
                shift
                ;;
            --disk)
                REPORT_MODE="disk"
                shift
                ;;
            --full)
                REPORT_MODE="full"
                shift
                ;;
            --warn)
                if [ $# -lt 2 ] || ! [[ "$2" =~ ^[0-9]+$ ]] || [ "$2" -lt 10 ] || [ "$2" -gt 99 ]; then
                    echo "Error: --warn requires an integer between 10 and 99." >&2
                    exit 2
                fi
                WARN_THRESHOLD="$2"
                shift 2
                ;;
            --format)
                if [ $# -lt 2 ] || { [ "$2" != "txt" ] && [ "$2" != "csv" ]; }; then
                    echo "Error: --format must be 'txt' or 'csv'." >&2
                    exit 2
                fi
                OUT_FORMAT="$2"
                shift 2
                ;;
            --out)
                if [ $# -lt 2 ] || [ -z "$2" ]; then
                    echo "Error: --out requires a file path." >&2
                    exit 2
                fi
                OUT_FILE="$2"
                shift 2
                ;;
            -h|--help)
                show_help
                exit 0
                ;;
            *)
                echo "Error: Unknown argument '$1'" >&2
                show_help >&2
                exit 2
                ;;
        esac
    done

    if [ "$INTERACTIVE" -eq 1 ]; then
        show_menu
    else
        run_and_save_report
        exit $?
    fi
}

main "$@"
