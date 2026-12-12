import pandas as pd
import matplotlib.pyplot as plt
import numpy as np
import math

class Dashboard:
    def __init__(self):
        df = pd.read_csv('hackathon_sim_results.csv')
        
        self.stop_log = []
        self.abandoned_log = []
        self.throughput_log = []
        self.carriage_log = []
        
        for _, row in df.iterrows():
            stop_idx = int(row['stop'])
            
            # Auto-parse booleans safely 
            smart = bool(row['smart']) if isinstance(row['smart'], bool) else str(row['smart']).strip().lower() == 'true'
            is_rush = bool(row['is_rush']) if isinstance(row['is_rush'], bool) else str(row['is_rush']).strip().lower() == 'true'
            
            self.stop_log.append({
                'stop': stop_idx, 'station': int(row['station']),
                'clear_time': float(row['clear_time']), 'smart': smart,
                'is_rush': is_rush, 'time': float(row['time'])
            })
            
            if int(row['abandoned']) > 0:
                for _ in range(int(row['abandoned'])):
                    self.abandoned_log.append({'stop_idx': stop_idx, 'smart': smart})
                    
            self.throughput_log.append({'time': float(row['time']), 'total': int(row['total_throughput'])})
            
            # Dynamically read 8 cars (or however many are in the CSV)
            car_dict = {'stop': stop_idx}
            car_cols = [col for col in df.columns if col.startswith('car_')]
            for col in car_cols:
                car_dict[col] = int(row[col])
            self.carriage_log.append(car_dict)

    @staticmethod
    def compute_p95(values):
        if not values: return 0.0
        s = sorted(values)
        idx = min(len(s) - 1, int(math.ceil(0.95 * len(s))) - 1)
        return s[max(0, idx)]

    def plot_results(self):
        if not self.stop_log:
            print("No completed station stops recorded yet.")
            return

        plt.style.use('ggplot')
        fig = plt.figure(figsize=(19.0, 11.5))
        gs = fig.add_gridspec(2, 3, wspace=0.25, hspace=0.35)

        ax_line = fig.add_subplot(gs[0, 0])
        ax_frust = fig.add_subplot(gs[0, 1])
        ax_thru = fig.add_subplot(gs[0, 2])
        ax_heat = fig.add_subplot(gs[1, 0])
        ax_bar = fig.add_subplot(gs[1, 1])
        ax_box = fig.add_subplot(gs[1, 2])

        stops = [row['stop'] for row in self.stop_log]
        dwells = [row['clear_time'] for row in self.stop_log]
        smart_flags = [row['smart'] for row in self.stop_log]

        window = min(20, max(5, len(dwells) // 10))
        moving_avg = [sum(dwells[max(0, i - window + 1):i + 1]) / len(dwells[max(0, i - window + 1):i + 1]) for i in range(len(dwells))]

        # 1. System Clearance Time
        start_idx = 0
        for i in range(1, len(smart_flags) + 1):
            if i == len(smart_flags) or smart_flags[i] != smart_flags[start_idx]:
                is_on = smart_flags[start_idx]
                x0 = stops[start_idx] - 0.5
                x1 = stops[i - 1] + 0.5
                
                ax_line.axvspan(x0, x1, color=('#dcfce7' if is_on else '#fee2e2'), alpha=0.55, zorder=0)
                mid_x = (x0 + x1) / 2.0
                ax_line.text(mid_x, max(dwells) * 1.04, "LEDs ON" if is_on else "LEDs OFF",
                             ha='center', va='bottom', fontsize=9, fontweight='bold', color=('#15803d' if is_on else '#b91c1c'))
                ax_frust.axvspan(x0, x1, color=('#dcfce7' if is_on else '#fee2e2'), alpha=0.35, zorder=0)
                start_idx = i

        ax_line.plot(stops, moving_avg, color='#111827', linewidth=2.8, zorder=4, label=f'Moving Avg ({window}-stop)')
        ax_line.plot(stops, dwells, color='#6b7280', linewidth=0.9, alpha=0.40, marker='o', markersize=3.0, zorder=2, label='Raw Stops')
        ax_line.set_title("System Clearance Time (LEDs OFF vs ON)", fontsize=11, fontweight='bold', pad=12)
        ax_line.set_xlabel("Stop #")
        ax_line.set_ylabel("Clearance Time (Seconds)")
        ax_line.set_ylim(0, 45.0 * 1.16)
        ax_line.legend(loc='upper right')

        # 2. Platform Abandonment
        if self.abandoned_log:
            abandons_per_stop = [sum(1 for a in self.abandoned_log if a['stop_idx'] == s) for s in range(len(stops))]
            window = max(5, len(abandons_per_stop) // 10)
            ma_abandons = [sum(abandons_per_stop[max(0, i-window+1):i+1])/len(abandons_per_stop[max(0, i-window+1):i+1]) for i in range(len(abandons_per_stop))]
            ax_frust.plot(range(len(ma_abandons)), ma_abandons, color='#f97316', linewidth=2.5)
            ax_frust.fill_between(range(len(ma_abandons)), ma_abandons, color='#fed7aa', alpha=0.4)
            ax_frust.set_title(f"Platform Abandonment ({window}-Stop MA)", fontsize=11, fontweight='bold')
            ax_frust.set_xlabel("Chronological Stop #")
            ax_frust.set_ylabel("Avg Despawned Agents")

        # 3. Daily Throughput
        if self.throughput_log:
            daily_totals = {}
            daily_smart_status = {}
            for r in self.stop_log:
                day = int(r['time'] // 1440.0) + 1
                if day not in daily_smart_status: daily_smart_status[day] = {'on': 0, 'off': 0}
                if r['smart']: daily_smart_status[day]['on'] += 1
                else: daily_smart_status[day]['off'] += 1

            for r in self.throughput_log:
                day = int(r['time'] // 1440.0) + 1
                daily_totals[day] = r['total']
                
            days = sorted(list(daily_totals.keys()))
            if len(days) > 0:
                daily_throughput = []
                prev = 0
                for d in days:
                    daily_throughput.append(daily_totals[d] - prev)
                    prev = daily_totals[d]
                
                ax_thru.plot(days, daily_throughput, color='#6b7280', marker='o', linewidth=2, label='Raw Daily Trend')
                
                off_thr = [daily_throughput[i] for i, d in enumerate(days) if daily_smart_status.get(d, {'on': 0})['on'] <= daily_smart_status.get(d, {'off': 0})['off']]
                on_thr = [daily_throughput[i] for i, d in enumerate(days) if daily_smart_status.get(d, {'on': 0})['on'] > daily_smart_status.get(d, {'off': 0})['off']]
                
                mean_off, mean_on = np.mean(off_thr) if off_thr else 0, np.mean(on_thr) if on_thr else 0
                
                if off_thr: ax_thru.axhline(mean_off, color='#ef4444', linestyle='--', linewidth=2.5, label=f'Avg OFF ({mean_off:.0f})')
                if on_thr: ax_thru.axhline(mean_on, color='#10b981', linestyle='--', linewidth=2.5, label=f'Avg ON ({mean_on:.0f})')
                
                if mean_off > 0 and mean_on > 0:
                    pct_diff = ((mean_on - mean_off) / mean_off) * 100
                    col = '#10b981' if pct_diff > 0 else '#ef4444'
                    ax_thru.text(days[len(days)//2], max(daily_throughput) * 1.05, f"Throughput Shift: {pct_diff:+.1f}%", 
                                 ha='center', va='bottom', fontsize=11, fontweight='bold', color=col)

                ax_thru.set_title("Daily System Throughput", fontsize=11, fontweight='bold')
                ax_thru.set_xlabel("Simulation Day")
                ax_thru.set_ylabel("Completed Journeys / 24h")
                ax_thru.set_xticks(days)
                ax_thru.legend(loc='lower left')

        # 4. Carriage Load Stats
        if self.carriage_log:
            num_cars = len([col for col in self.carriage_log[0].keys() if col.startswith('car_')])
            car_indices = [f'car_{i}' for i in range(num_cars)]
            
            off_loads = {c: [] for c in car_indices}
            on_loads = {c: [] for c in car_indices}
            
            for i, r in enumerate(self.carriage_log):
                target = on_loads if self.stop_log[i]['smart'] else off_loads
                for c in car_indices: target[c].append(r[c])
                
            off_means = [np.mean(off_loads[c]) if off_loads[c] else 0 for c in car_indices]
            on_means = [np.mean(on_loads[c]) if on_loads[c] else 0 for c in car_indices]
            
            w, x = 0.35, np.arange(num_cars)
            if any(off_means): ax_heat.bar(x - w/2, off_means, width=w, color='#94a3b8', label='LEDs OFF')
            if any(on_means): ax_heat.bar(x + w/2, on_means, width=w, color='#3b82f6', label='LEDs ON')
            
            ax_heat.set_title("Avg Carriage Load at Departure", fontsize=11, fontweight='bold')
            ax_heat.set_xticks(x)
            ax_heat.set_xticklabels([f"C{i}" for i in range(num_cars)])
            ax_heat.set_ylabel("Average Passengers")
            
            if any(off_means) or any(on_means):
                ax_heat.legend()
                tot_off, tot_on = sum(off_means), sum(on_means)
                if tot_off > 0 and tot_on > 0:
                    diff = ((tot_on - tot_off) / tot_off) * 100
                    col = '#10b981' if diff > 0 else '#ef4444'
                    ax_heat.text(x[-1] / 2.0, max(max(off_means), max(on_means)) * 1.15, f"Total Payload Shift: {diff:+.1f}%", 
                                 ha='center', fontsize=10, fontweight='bold', color=col, bbox=dict(facecolor='white', alpha=0.9, edgecolor='none'))

        # 5. Clearance Stats
        off_dwells_peak = [r['clear_time'] for r in self.stop_log if not r['smart'] and r['is_rush']]
        on_dwells_peak = [r['clear_time'] for r in self.stop_log if r['smart'] and r['is_rush']]

        categories, means, p95s = [], [], []
        if off_dwells_peak: categories.extend(["LEDs OFF"]); means.append(np.mean(off_dwells_peak)); p95s.append(self.compute_p95(off_dwells_peak))
        if on_dwells_peak: categories.extend(["LEDs ON"]); means.append(np.mean(on_dwells_peak)); p95s.append(self.compute_p95(on_dwells_peak))
            
        if categories:
            x_pos, w = np.arange(len(categories)), 0.35
            ax_bar.bar(x_pos - w/2, means, width=w, color='#3b82f6', label='Mean')
            ax_bar.bar(x_pos + w/2, p95s, width=w, color='#f97316', label='P95 Peak')
            
            for i in range(len(categories)):
                if categories[i] == "LEDs ON" and "LEDs OFF" in categories:
                    off_idx = categories.index("LEDs OFF")
                    m_diff, p_diff = ((means[i] - means[off_idx]) / means[off_idx]) * 100, ((p95s[i] - p95s[off_idx]) / p95s[off_idx]) * 100
                    ax_bar.text(x_pos[i] - w/2, means[i] + 0.5, f"{means[i]:.1f}s\n({m_diff:+.1f}%)", ha='center', fontsize=9, fontweight='bold', color='#1e3a8a')
                    ax_bar.text(x_pos[i] + w/2, p95s[i] + 0.5, f"{p95s[i]:.1f}s\n({p_diff:+.1f}%)", ha='center', fontsize=9, fontweight='bold', color='#7c2d12')
                else:
                    ax_bar.text(x_pos[i] - w/2, means[i] + 0.5, f"{means[i]:.1f}s", ha='center', fontsize=9, fontweight='bold')
                    ax_bar.text(x_pos[i] + w/2, p95s[i] + 0.5, f"{p95s[i]:.1f}s", ha='center', fontsize=9, fontweight='bold')
            
            ax_bar.set_xticks(x_pos); ax_bar.set_xticklabels(categories)
            ax_bar.set_title("Peak Rush-Hour Clearance Stats", fontsize=11, fontweight='bold')
            ax_bar.set_ylabel("Clearance Time (Seconds)")
            ax_bar.set_ylim(0, max(p95s) * 1.25 if p95s else 45)
            ax_bar.legend(loc='upper right')

        # 6. Clearance Variance Box Plot
        if off_dwells_peak or on_dwells_peak:
            data, labels, colors = [], [], []
            if off_dwells_peak: data.append(off_dwells_peak); labels.append("LEDs OFF"); colors.append('#fca5a5')
            if on_dwells_peak: data.append(on_dwells_peak); labels.append("LEDs ON"); colors.append('#86efac')
                
            box = ax_box.boxplot(data, tick_labels=labels, patch_artist=True)
            for patch, color in zip(box['boxes'], colors): patch.set_facecolor(color)
            ax_box.set_title("Peak Rush-Hour Clearance Variance", fontsize=11, fontweight='bold')
            ax_box.set_ylabel("Clearance Time (Seconds)")

        plt.subplots_adjust(left=0.04, right=0.96, top=0.94, bottom=0.08)
        plt.show()

if __name__ == "__main__":
    dash = Dashboard()
    dash.plot_results()