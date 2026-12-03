'use client';
import { useEffect, useState } from 'react';
import { Opportunity } from './layout';

export default function Home() {
  const [opportunities, setOpportunities] = useState<Opportunity[]>([]);

  useEffect(() => {
    fetch('http://funding-radar-api:5000/api/opportunities')
      .then(res => res.json())
      .then(data => setOpportunities(data));
  }, []);

  return (
    <div className="p-8 max-w-4xl mx-auto">
      <h1 className="text-3xl font-bold mb-6 text-blue-800">Funding Radar Inbaks</h1>
      <p className="mb-4 text-gray-600">Automatisk spaning av forsknings- och innovationsbidrag.</p>
      
      <div className="overflow-x-auto">
        <table className="w-full text-left border-collapse">
          <thead>
            <tr className="border-b bg-gray-100">
              <th className="p-2">Utlösning</th>
              <th className="p-2">Källa</th>
              <th className="p-2">Deadline</th>
              <th className="p-2">Match (%)</th>
              <th className="p-2">Status</th>
            </tr>
          </thead>
          <tbody>
            {opportunities.map(op => (
              <tr key={op.id} className="border-b hover:bg-gray-50">
                <td className="p-2 font-medium">{op.title}</td>
                <td className="p-2">{op.sourceName}</td>
                <td className="p-2">{op.deadline?.toLocaleDateString()}</td>
                <td className="p-2">
                  <span className={`px-2 py-1 rounded text-sm ${
                    (op.matchScore ?? 0) > 70 ? 'bg-green-100 text-green-800' : 'bg-gray-100'
                  }`}>
                    {op.matchScore?.toFixed(0)}%
                  </span>
                </td>
                <td className="p-2">{op.status}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
}
