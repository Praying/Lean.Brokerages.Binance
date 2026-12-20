/*
 * QUANTCONNECT.COM - Democratizing Finance, Empowering Individuals.
 * Lean Algorithmic Trading Engine v2.0. Copyright 2014 QuantConnect Corporation.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */

namespace QuantConnect.Brokerages.Binance.Enums
{
    /// <summary>
    /// Identifies how many positions the account holds per symbol, and what an order does to them.
    /// </summary>
    public enum BinancePositionMode
    {
        /// <summary>
        /// A symbol holds one net position, and an order opens or closes it.
        /// </summary>
        OneWay,

        /// <summary>
        /// A symbol holds a separate long and a separate short position, and an order opens or closes exactly one of them.
        /// This brokerage does not send a position side with its orders yet, so the exchange refuses them in hedge mode.
        /// </summary>
        Hedge,
    }
}
